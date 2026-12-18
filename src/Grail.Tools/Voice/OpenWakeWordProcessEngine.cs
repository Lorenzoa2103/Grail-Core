using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Grail.Core.Voice;

namespace Grail.Tools.Voice;

/// <summary>
/// Local-only openWakeWord (Apache-2.0) wake-word engine running as a child Python stdio worker.
/// Never invokes a shell (UseShellExecute = false), never sends audio over the network,
/// and terminates the child process tree on Reset/Dispose.
/// </summary>
public sealed class OpenWakeWordProcessEngine : IWakeWordEngine
{
    private const string WorkerRelativePath = @"Assets\openwakeword_worker.py";

    private readonly Lock _gate = new();
    private readonly string? _pythonPath;
    private readonly string _workerScriptPath;
    private readonly string? _modelPath;
    private Process? _process;
    private bool _disposed;

    public WakeWordEngineKind Kind => WakeWordEngineKind.OpenWakeWord;
    public string EngineName => "openWakeWord (locale)";
    public bool IsAvailable { get; private set; }
    public string AvailabilityNote { get; private set; }

    public OpenWakeWordProcessEngine(string? customPythonPath = null, string? customModelPath = null, string? baseDirectory = null)
    {
        _modelPath = string.IsNullOrWhiteSpace(customModelPath) ? null : customModelPath.Trim();
        string root = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        _workerScriptPath = Path.Combine(root, WorkerRelativePath);
        _pythonPath = ResolvePythonExecutable(customPythonPath, root);

        (IsAvailable, AvailabilityNote) = ProbeAvailability();
    }

    public WakeWordDetectionResult ProcessAudioChunk(ReadOnlySpan<byte> pcm16kMono, double threshold)
    {
        if (!IsAvailable || pcm16kMono.IsEmpty)
        {
            return WakeWordDetectionResult.None(EngineName);
        }

        lock (_gate)
        {
            if (_disposed || !EnsureWorkerStartedLocked())
            {
                return WakeWordDetectionResult.None(EngineName);
            }

            try
            {
                Process proc = _process!;
                Span<byte> header = stackalloc byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)pcm16kMono.Length);
                Stream stdin = proc.StandardInput.BaseStream;
                stdin.Write(header);
                stdin.Write(pcm16kMono);
                stdin.Flush();

                string? line = proc.StandardOutput.ReadLine();
                if (string.IsNullOrWhiteSpace(line))
                {
                    StopWorkerLocked();
                    return WakeWordDetectionResult.None(EngineName);
                }

                using JsonDocument doc = JsonDocument.Parse(line);
                double score = doc.RootElement.TryGetProperty("score", out JsonElement s) && s.TryGetDouble(out double v)
                    ? v
                    : 0.0;
                return new WakeWordDetectionResult(score >= threshold, score, EngineName);
            }
            catch
            {
                StopWorkerLocked();
                return WakeWordDetectionResult.None(EngineName);
            }
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            if (_process is { HasExited: false })
            {
                try
                {
                    Span<byte> zero = stackalloc byte[4];
                    zero.Clear();
                    _process.StandardInput.BaseStream.Write(zero);
                    _process.StandardInput.BaseStream.Flush();
                    _ = _process.StandardOutput.ReadLine();
                    return;
                }
                catch
                {
                    // Fall through and restart cleanly.
                }
            }

            StopWorkerLocked();
        }
    }

    public void StopWorker()
    {
        lock (_gate)
        {
            StopWorkerLocked();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StopWorkerLocked();
        }
    }

    private (bool Available, string Note) ProbeAvailability()
    {
        if (string.IsNullOrWhiteSpace(_pythonPath))
        {
            return (false, "Python non trovato. Installa Python 3 e poi esegui: pip install openwakeword");
        }

        if (!File.Exists(_workerScriptPath))
        {
            return (false, $"Script worker openWakeWord mancante ({WorkerRelativePath}).");
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = _pythonPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("import openwakeword, numpy");

            using Process? probe = Process.Start(psi);
            if (probe is null || !probe.WaitForExit(4000))
            {
                try { probe?.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return (false, "Verifica openWakeWord scaduta.");
            }

            return probe.ExitCode == 0
                ? (true, string.IsNullOrWhiteSpace(_modelPath)
                    ? "openWakeWord pronto (modelli integrati). Per \"Hey Grail\" personalizzato indica un file .onnx."
                    : $"openWakeWord pronto (modello: {Path.GetFileName(_modelPath)}).")
                : (false, "openWakeWord non installato in Python. Esegui: pip install openwakeword");
        }
        catch (Exception ex)
        {
            return (false, $"Impossibile verificare openWakeWord: {ex.Message}");
        }
    }

    private bool EnsureWorkerStartedLocked()
    {
        if (_process is { HasExited: false })
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(_pythonPath) || !File.Exists(_workerScriptPath))
        {
            return false;
        }

        StopWorkerLocked();

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = _pythonPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("-u");
            psi.ArgumentList.Add(_workerScriptPath);
            if (!string.IsNullOrWhiteSpace(_modelPath))
            {
                psi.ArgumentList.Add("--model");
                psi.ArgumentList.Add(_modelPath);
            }

            Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            // Wait for ready handshake with bounded timeout.
            Task<string?> readyTask = proc.StandardOutput.ReadLineAsync();
            if (!readyTask.Wait(TimeSpan.FromSeconds(15)) || string.IsNullOrWhiteSpace(readyTask.Result))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                proc.Dispose();
                return false;
            }

            _process = proc;
            return true;
        }
        catch
        {
            StopWorkerLocked();
            return false;
        }
    }

    private void StopWorkerLocked()
    {
        Process? proc = _process;
        _process = null;
        if (proc is null)
        {
            return;
        }

        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(1000);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
        finally
        {
            proc.Dispose();
        }
    }

    private static string? ResolvePythonExecutable(string? customPath, string baseDirectory)
    {
        if (!string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath))
        {
            return customPath;
        }

        string bundledVenv = OpenWakeWordInstaller.GetBundledVenvPythonPath(baseDirectory);
        if (File.Exists(bundledVenv))
        {
            return bundledVenv;
        }

        string managedVenv = OpenWakeWordInstaller.GetManagedVenvPythonPath();
        if (File.Exists(managedVenv))
        {
            return managedVenv;
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string candidate = Path.Combine(dir, "python.exe");
            // Skip Microsoft Store alias stub which exits with a prompt instead of running Python.
            if (candidate.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
