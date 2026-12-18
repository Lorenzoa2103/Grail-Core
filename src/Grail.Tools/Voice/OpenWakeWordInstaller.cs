using System.Diagnostics;

namespace Grail.Tools.Voice;

public sealed record OpenWakeWordInstallResult(
    bool IsSuccess,
    string? PythonPath,
    string Message,
    bool OpenedFallbackPage = false);

/// <summary>
/// Automated, isolated installer for official openWakeWord (dscripka/openWakeWord, Apache-2.0)
/// inside %LOCALAPPDATA%\Grail\runtime\openwakeword\.venv. Never invokes a shell.
/// </summary>
public static class OpenWakeWordInstaller
{
    public const string PythonWingetId = "Python.Python.3.12";
    public const string PythonDownloadUrl = "https://www.python.org/downloads/windows/";

    public static string GetManagedVenvDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grail", "runtime", "openwakeword", ".venv");

    public static string GetManagedVenvPythonPath() =>
        Path.Combine(GetManagedVenvDirectory(), "Scripts", "python.exe");

    public static string GetBundledVenvPythonPath(string? baseDirectory = null)
    {
        string root = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        return Path.Combine(root, "runtime", "openwakeword", ".venv", "Scripts", "python.exe");
    }

    public static async Task<OpenWakeWordInstallResult> InstallAsync(
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        string bundled = GetBundledVenvPythonPath();
        if (File.Exists(bundled))
        {
            return new OpenWakeWordInstallResult(true, bundled, "openWakeWord già preinstallato nel pacchetto Grail.");
        }

        string? systemPython = FindSystemPython();
        if (systemPython is null)
        {
            progress?.Report("Python 3 non trovato: installazione automatica tramite winget...");
            var (pyOk, pyErr) = await RunAsync("winget",
                ["install", "--id", PythonWingetId, "--exact", "--accept-package-agreements", "--accept-source-agreements", "--silent"],
                TimeSpan.FromMinutes(6), cancellationToken).ConfigureAwait(false);

            systemPython = FindSystemPython();
            if (!pyOk || systemPython is null)
            {
                TryOpenUrl(PythonDownloadUrl);
                return new OpenWakeWordInstallResult(
                    false,
                    null,
                    $"Python 3 non è disponibile ({pyErr ?? "winget non riuscito"}). Ho aperto python.org: installalo e poi ripremi \"Installa openWakeWord\".",
                    OpenedFallbackPage: true);
            }
        }

        string venvDir = GetManagedVenvDirectory();
        string venvPython = GetManagedVenvPythonPath();
        if (!File.Exists(venvPython))
        {
            progress?.Report("Creazione ambiente isolato Python per openWakeWord...");
            Directory.CreateDirectory(Path.GetDirectoryName(venvDir)!);
            var (venvOk, venvErr) = await RunAsync(systemPython, ["-m", "venv", venvDir], TimeSpan.FromMinutes(3), cancellationToken).ConfigureAwait(false);
            if (!venvOk || !File.Exists(venvPython))
            {
                return new OpenWakeWordInstallResult(false, null, $"Creazione ambiente Python fallita ({venvErr ?? "errore sconosciuto"}).");
            }
        }

        progress?.Report("Installazione openWakeWord e numpy (può richiedere 1-2 minuti)...");
        var (pipOk, pipErr) = await RunAsync(venvPython,
            ["-m", "pip", "install", "--no-cache-dir", "--quiet", "openwakeword", "numpy"],
            TimeSpan.FromMinutes(10), cancellationToken).ConfigureAwait(false);
        if (!pipOk)
        {
            return new OpenWakeWordInstallResult(false, null, $"Installazione pip di openWakeWord fallita ({pipErr ?? "verifica la connessione"}).");
        }

        return new OpenWakeWordInstallResult(
            true,
            venvPython,
            "openWakeWord installato correttamente nell'ambiente isolato di Grail. Riavvia l'ascolto wake word per usarlo subito.");
    }

    private static string? FindSystemPython()
    {
        var candidates = new List<string>();
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (string ver in new[] { "Python312", "Python311", "Python313", "Python310" })
        {
            candidates.Add(Path.Combine(local, "Programs", "Python", ver, "python.exe"));
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                candidates.Add(Path.Combine(dir.Trim('"'), "python.exe"));
            }
        }

        return candidates
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(p => !p.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) && File.Exists(p));
    }

    private static async Task<(bool Ok, string? Error)> RunAsync(string fileName, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (string arg in args) psi.ArgumentList.Add(arg);

            using Process? proc = Process.Start(psi);
            if (proc is null) return (false, "processo non avviato");

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            Task<string> errTask = proc.StandardError.ReadToEndAsync(cts.Token);
            Task<string> outTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            string err = (await errTask.ConfigureAwait(false)).Trim();
            _ = await outTask.ConfigureAwait(false);
            return proc.ExitCode == 0 ? (true, null) : (false, string.IsNullOrWhiteSpace(err) ? $"codice {proc.ExitCode}" : err.Split('\n')[0].Trim());
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static void TryOpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); } catch { }
    }
}
