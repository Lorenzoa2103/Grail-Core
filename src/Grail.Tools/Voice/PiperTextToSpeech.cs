using System.Diagnostics;
using System.Media;
using System.Runtime.Versioning;
using Grail.Core.Voice;

namespace Grail.Tools.Voice;

/// <summary>
/// Voce moderna locale con Piper (rhasspy/piper, MIT, repo 10k+ stelle): sintesi neurale
/// offline, molto meno robotica di Windows SAPI. Richiede un download una tantum dichiarato
/// onestamente in impostazioni: piper.exe + voce italiana .onnx (es. it_IT-paola-medium)
/// in runtime\piper accanto all'exe, in %LOCALAPPDATA%\Grail\piper, oppure piper nel PATH.
/// Se Piper non è presente il compositore ripiega sulla voce Windows integrata.
/// Nessun processo resta acceso a riposo: Piper parte solo per pronunciare e poi si chiude.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PiperTextToSpeech : ITextToSpeechEngine
{
    private readonly Lock _gate = new();
    private Process? _activeProcess;
    private SoundPlayer? _player;
    private bool _disposed;

    public bool IsSpeaking
    {
        get
        {
            lock (_gate)
            {
                return _activeProcess is { HasExited: false } || _player is not null;
            }
        }
    }

    public bool IsAvailable => TryResolve(out _, out _);

    public string AvailabilityNote => IsAvailable
        ? "Piper locale pronto: voce neurale moderna, offline."
        : "Piper non installato: serve scaricare piper.exe e una voce italiana .onnx in %LOCALAPPDATA%\\Grail\\piper. Intanto uso la voce Windows integrata.";

    public static bool TryResolve(out string? executablePath, out string? voiceModelPath)
    {
        executablePath = null;
        voiceModelPath = null;
        foreach (string dir in CandidateDirectories())
        {
            string exe = Path.Combine(dir, "piper.exe");
            if (!File.Exists(exe))
            {
                continue;
            }

            string? voice = Directory.EnumerateFiles(dir, "it_IT*.onnx", SearchOption.TopDirectoryOnly)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault()
                ?? Directory.EnumerateFiles(dir, "*.onnx", SearchOption.TopDirectoryOnly)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();
            if (voice is not null)
            {
                executablePath = exe;
                voiceModelPath = voice;
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> CandidateDirectories()
    {
        yield return Path.Combine(AppContext.BaseDirectory, "runtime", "piper");
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Grail", "piper");
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string part in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                yield return part.Trim();
            }
        }
    }

    public async Task SpeakAsync(string text, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string clean = WindowsSapiTextToSpeech.CleanForSpeech(text);
        if (string.IsNullOrWhiteSpace(clean) || !TryResolve(out string? exe, out string? voice))
        {
            throw new InvalidOperationException(AvailabilityNote);
        }

        string wavPath = Path.Combine(Path.GetTempPath(), $"grail-piper-{Guid.NewGuid():N}.wav");
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = exe!,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("--model");
            startInfo.ArgumentList.Add(voice!);
            startInfo.ArgumentList.Add("--output_file");
            startInfo.ArgumentList.Add(wavPath);

            using Process process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Avvio Piper fallito.");
            lock (_gate)
            {
                _activeProcess = process;
            }

            await process.StandardInput.WriteLineAsync(clean.AsMemory(), cancellationToken).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (process.ExitCode != 0 || !File.Exists(wavPath))
            {
                string error = await process.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                throw new InvalidOperationException($"Piper non ha generato audio: {error.Trim()}");
            }

            using var player = new SoundPlayer(wavPath);
            lock (_gate)
            {
                _player = player;
            }

            await Task.Run(player.PlaySync, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                _activeProcess = null;
                _player = null;
            }

            try { File.Delete(wavPath); } catch { /* file temporaneo */ }
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            try { _player?.Stop(); } catch { /* ignore */ }
            try
            {
                if (_activeProcess is { HasExited: false })
                {
                    _activeProcess.Kill(entireProcessTree: true);
                }
            }
            catch { /* ignore */ }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }
}

/// <summary>Piper moderno se installato, altrimenti voce Windows integrata: mai silenzio a sorpresa.</summary>
[SupportedOSPlatform("windows")]
public sealed class CompositeTextToSpeech(PiperTextToSpeech piper, WindowsSapiTextToSpeech fallback)
    : ITextToSpeechEngine
{
    public bool IsSpeaking => piper.IsSpeaking || fallback.IsSpeaking;

    public string ActiveEngineNote => piper.IsAvailable ? piper.AvailabilityNote : fallbackNote;
    private string fallbackNote => piper.AvailabilityNote;

    public async Task SpeakAsync(string text, CancellationToken cancellationToken)
    {
        if (piper.IsAvailable)
        {
            try
            {
                await piper.SpeakAsync(text, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Piper presente ma rotto: ripiega sulla voce Windows invece di restare muto.
            }
        }

        await fallback.SpeakAsync(text, cancellationToken).ConfigureAwait(false);
    }

    public void Stop()
    {
        piper.Stop();
        fallback.Stop();
    }

    public void Dispose()
    {
        piper.Dispose();
        fallback.Dispose();
    }
}
