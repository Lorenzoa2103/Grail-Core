using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Grail.Core.DelegatedWorker;
using Grail.Core.Security;
using Grail.Core.Web;
using Grail.Tools.Web;

namespace Grail.Tools.DelegatedWorker;

/// <summary>
/// Genuine Windows runtime manager for local self-hosted n8n (<c>n8n-io/n8n</c>, official npm package <c>n8n</c>).
/// Detects bundled/preinstalled n8n (ready for the final exe under <c>runtime/n8n</c>), Grail-local runtime
/// (<c>%LOCALAPPDATA%\Grail\delegated-worker\n8n</c>), or global npm/PATH installation.
/// Never invokes a free shell (<c>UseShellExecute = false</c>, <c>ArgumentList</c> only), always binds strictly
/// to <c>127.0.0.1</c>, and disables n8n telemetry/diagnostics by default.
/// </summary>
public sealed class WindowsN8nRuntimeManager : IN8nRuntimeManager
{
    private readonly string _runtimeDirectory;
    private readonly string _bundledDirectory;
    private readonly string _userDataDirectory;
    private readonly IBrowserLauncher _browserLauncher;
    private readonly Lock _procGate = new();
    private Process? _managedProcess;

    public WindowsN8nRuntimeManager(
        string? runtimeDirectory = null,
        string? bundledDirectory = null,
        string? userDataDirectory = null,
        IBrowserLauncher? browserLauncher = null)
    {
        _runtimeDirectory = string.IsNullOrWhiteSpace(runtimeDirectory)
            ? DelegatedWorkerDefaults.GetDefaultN8nRuntimeDirectory()
            : runtimeDirectory;
        _bundledDirectory = string.IsNullOrWhiteSpace(bundledDirectory)
            ? DelegatedWorkerDefaults.GetDefaultBundledN8nDirectory()
            : bundledDirectory;
        _userDataDirectory = string.IsNullOrWhiteSpace(userDataDirectory)
            ? DelegatedWorkerDefaults.GetDefaultN8nUserDataDirectory()
            : userDataDirectory;
        _browserLauncher = browserLauncher ?? new WindowsBrowserLauncher();
    }

    public bool IsManagedProcessRunning
    {
        get
        {
            lock (_procGate)
            {
                return _managedProcess is { HasExited: false };
            }
        }
    }

    public N8nEnvironmentStatus InspectEnvironment(int port)
    {
        int safePort = port is >= DelegatedWorkerDefaults.MinPort and <= DelegatedWorkerDefaults.MaxPort
            ? port
            : DelegatedWorkerDefaults.DefaultN8nPort;
        string baseUrl = $"http://{DelegatedWorkerDefaults.DefaultN8nHost}:{safePort}";

        string? nodePath = FindNodeExecutable();
        bool nodeInstalled = !string.IsNullOrWhiteSpace(nodePath);
        string? nodeVersion = nodeInstalled ? ReadNodeVersion(nodePath!) : null;
        string? npmCliPath = nodeInstalled ? FindNpmScript(nodePath!, "npm-cli.js") : null;

        (bool n8nInstalled, string? entryPath, string? n8nVersion, string source) = DetectN8nInstall();
        bool running = IsManagedProcessRunning;

        string summary;
        if (!nodeInstalled)
        {
            summary = "Node.js non è installato su questo PC. Installa Node.js LTS (gratuito) per poter eseguire n8n locale.";
        }
        else if (!n8nInstalled)
        {
            summary = $"Node.js trovato ({nodeVersion ?? "presente"}), ma n8n locale non è ancora installato. Premi \"Installa n8n (automatico)\".";
        }
        else if (running)
        {
            summary = $"n8n locale ({n8nVersion ?? "installato"}, {source}) avviato da Grail su {baseUrl}.";
        }
        else
        {
            summary = $"n8n locale installato ({n8nVersion ?? "presente"}, {source}) ma al momento spento. Premi \"Avvia n8n\".";
        }

        return new N8nEnvironmentStatus(
            NodeInstalled: nodeInstalled,
            NodeExecutablePath: nodePath,
            NodeVersion: nodeVersion,
            NpmCliScriptPath: npmCliPath,
            N8nInstalled: n8nInstalled,
            N8nEntryScriptPath: entryPath,
            N8nVersion: n8nVersion,
            InstallSource: source,
            IsManagedProcessRunning: running,
            IsHealthy: false,
            BaseUrl: baseUrl,
            HonestSummary: summary);
    }

    public async Task<N8nInstallResult> InstallN8nAsync(CancellationToken cancellationToken = default)
    {
        (bool already, string? existingEntry, string? existingVer, string existingSource) = DetectN8nInstall();
        if (already && !string.IsNullOrWhiteSpace(existingEntry))
        {
            return new N8nInstallResult(
                true,
                "already_installed",
                existingVer,
                existingEntry,
                $"n8n è già installato ({existingVer ?? "presente"}, {existingSource}).");
        }

        string? nodePath = FindNodeExecutable();
        if (string.IsNullOrWhiteSpace(nodePath))
        {
            return new N8nInstallResult(
                false,
                "missing_node",
                null,
                null,
                "Node.js non trovato su questo PC. Installa prima Node.js LTS (gratuito).");
        }

        string? npmCliPath = FindNpmScript(nodePath, "npm-cli.js");
        if (string.IsNullOrWhiteSpace(npmCliPath))
        {
            return new N8nInstallResult(
                false,
                "missing_npm",
                null,
                null,
                "Script npm-cli.js non trovato accanto a Node.js. Verifica la tua installazione di Node.js.");
        }

        Directory.CreateDirectory(_runtimeDirectory);

        var psi = new ProcessStartInfo
        {
            FileName = nodePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _runtimeDirectory
        };
        psi.ArgumentList.Add(npmCliPath);
        psi.ArgumentList.Add("install");
        psi.ArgumentList.Add("--prefix");
        psi.ArgumentList.Add(_runtimeDirectory);
        psi.ArgumentList.Add("--no-audit");
        psi.ArgumentList.Add("--no-fund");
        psi.ArgumentList.Add(DelegatedWorkerDefaults.OfficialN8nPackageSpec);

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
            {
                return new N8nInstallResult(false, "npm", null, null, "Impossibile avviare npm per installare n8n.");
            }

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            _ = await stdoutTask.ConfigureAwait(false);
            string stderr = await stderrTask.ConfigureAwait(false);

            if (process.ExitCode != 0)
            {
                string safeErr = SecretRedactor.Redact(stderr, null);
                if (safeErr.Length > 260)
                {
                    safeErr = safeErr[..260] + "…";
                }

                return new N8nInstallResult(
                    false,
                    "npm",
                    null,
                    null,
                    $"Installazione n8n fallita (codice {process.ExitCode}): {safeErr}");
            }

            (bool installed, string? entryPath, string? version, _) = DetectN8nInstall();
            if (!installed || string.IsNullOrWhiteSpace(entryPath))
            {
                return new N8nInstallResult(
                    false,
                    "npm",
                    null,
                    null,
                    "npm ha terminato senza errori ma lo script di avvio n8n non è stato trovato nella cartella locale.");
            }

            return new N8nInstallResult(
                true,
                "npm",
                version,
                entryPath,
                $"n8n ufficiale ({version ?? "latest"}) installato e configurato localmente con successo.");
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            throw;
        }
        catch (Exception ex)
        {
            return new N8nInstallResult(
                false,
                "npm",
                null,
                null,
                $"Errore durante l'installazione di n8n: {SecretRedactor.Redact(ex.Message, null)}");
        }
    }

    public async Task<N8nInstallResult> InstallNodeGuidedAsync(CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(FindNodeExecutable()))
        {
            return new N8nInstallResult(true, "already_installed", null, null, "Node.js è già installato su questo PC.");
        }

        string? winget = FindOnPath("winget.exe");
        if (!string.IsNullOrWhiteSpace(winget))
        {
            var psi = new ProcessStartInfo
            {
                FileName = winget,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("install");
            psi.ArgumentList.Add("--id");
            psi.ArgumentList.Add(DelegatedWorkerDefaults.NodeWingetPackageId);
            psi.ArgumentList.Add("--exact");
            psi.ArgumentList.Add("--accept-package-agreements");
            psi.ArgumentList.Add("--accept-source-agreements");

            try
            {
                using var process = Process.Start(psi);
                if (process is not null)
                {
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeoutCts.CancelAfter(TimeSpan.FromMinutes(4));
                    await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                    if (process.ExitCode == 0)
                    {
                        return new N8nInstallResult(true, "winget", null, null,
                            "Node.js LTS installato tramite winget. Premi \"Aggiorna stato\" e poi \"Installa n8n (automatico)\".");
                    }
                }
            }
            catch
            {
                // Fall through to official download page.
            }
        }

        bool opened = TryOpenExternalUrl(DelegatedWorkerDefaults.OfficialNodeDownloadUrl, out _);
        return new N8nInstallResult(
            opened,
            opened ? "official_download_page" : "manual_required",
            null,
            null,
            opened
                ? $"Aperto {DelegatedWorkerDefaults.OfficialNodeDownloadUrl} per installare Node.js LTS. Dopo l'installazione premi \"Aggiorna stato\"."
                : $"Impossibile avviare l'installazione automatica. Scarica Node.js LTS da {DelegatedWorkerDefaults.OfficialNodeDownloadUrl}.",
            LaunchedExternalBrowser: opened);
    }

    public Task<N8nProcessResult> StartAsync(int port, string encryptionKey, CancellationToken cancellationToken = default)
    {
        if (IsManagedProcessRunning)
        {
            return Task.FromResult(new N8nProcessResult(true, true, $"n8n locale è già in esecuzione su http://127.0.0.1:{port}."));
        }

        string? nodePath = FindNodeExecutable();
        if (string.IsNullOrWhiteSpace(nodePath))
        {
            return Task.FromResult(new N8nProcessResult(false, false, "Node.js non trovato. Installa prima Node.js LTS."));
        }

        (bool installed, string? entryPath, _, _) = DetectN8nInstall();
        if (!installed || string.IsNullOrWhiteSpace(entryPath))
        {
            return Task.FromResult(new N8nProcessResult(false, false, "n8n locale non è installato. Premi \"Installa n8n (automatico)\"."));
        }

        Directory.CreateDirectory(_userDataDirectory);

        var psi = new ProcessStartInfo
        {
            FileName = nodePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _userDataDirectory
        };
        psi.ArgumentList.Add(entryPath);
        psi.ArgumentList.Add("start");

        // Strictly loopback-only, zero telemetry, DPAPI-backed encryption key.
        psi.Environment["N8N_HOST"] = DelegatedWorkerDefaults.DefaultN8nHost;
        psi.Environment["N8N_LISTEN_ADDRESS"] = DelegatedWorkerDefaults.DefaultN8nHost;
        psi.Environment["N8N_PORT"] = port.ToString(CultureInfo.InvariantCulture);
        psi.Environment["N8N_PROTOCOL"] = "http";
        psi.Environment["WEBHOOK_URL"] = $"http://{DelegatedWorkerDefaults.DefaultN8nHost}:{port}/";
        psi.Environment["N8N_USER_FOLDER"] = _userDataDirectory;
        psi.Environment["N8N_DIAGNOSTICS_ENABLED"] = "false";
        psi.Environment["N8N_VERSION_NOTIFICATIONS_ENABLED"] = "false";
        psi.Environment["N8N_PERSONALIZATION_ENABLED"] = "false";
        psi.Environment["N8N_TEMPLATES_ENABLED"] = "false";
        if (!string.IsNullOrWhiteSpace(encryptionKey))
        {
            psi.Environment["N8N_ENCRYPTION_KEY"] = encryptionKey;
        }

        try
        {
            var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            if (!process.Start())
            {
                process.Dispose();
                return Task.FromResult(new N8nProcessResult(false, false, "Impossibile avviare il processo n8n locale."));
            }

            // Drain streams asynchronously so the child process never blocks on full stdout/stderr pipes.
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            lock (_procGate)
            {
                _managedProcess = process;
            }

            return Task.FromResult(new N8nProcessResult(
                true,
                true,
                $"n8n locale avviato su http://127.0.0.1:{port} (può richiedere qualche secondo al primo avvio)."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(new N8nProcessResult(
                false,
                false,
                $"Errore durante l'avvio di n8n locale: {SecretRedactor.Redact(ex.Message, null)}"));
        }
    }

    public Task<N8nProcessResult> StopAsync(CancellationToken cancellationToken = default)
    {
        Process? proc;
        lock (_procGate)
        {
            proc = _managedProcess;
            _managedProcess = null;
        }

        if (proc is null)
        {
            return Task.FromResult(new N8nProcessResult(true, false, "n8n locale non era avviato da Grail."));
        }

        try
        {
            TryKillProcessTree(proc);
            proc.Dispose();
            return Task.FromResult(new N8nProcessResult(true, false, "n8n locale fermato correttamente."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(new N8nProcessResult(false, false, $"Errore durante l'arresto di n8n: {ex.Message}"));
        }
    }

    public bool TryOpenEditorInBrowser(int port, out string message)
    {
        string url = $"http://{DelegatedWorkerDefaults.DefaultN8nHost}:{port}";
        try
        {
            _browserLauncher.OpenUrl(url);
            message = $"Aperto l'editor locale n8n su {url}.";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Impossibile aprire {url} nel browser: {SecretRedactor.Redact(ex.Message, null)}";
            return false;
        }
    }

    public bool TryOpenExternalUrl(string httpsUrl, out string message)
    {
        if (!Uri.TryCreate(httpsUrl, UriKind.Absolute, out Uri? uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            message = "Indirizzo esterno non valido (richiesto HTTPS).";
            return false;
        }

        try
        {
            _browserLauncher.OpenUrl(uri.AbsoluteUri);
            message = $"Aperta la pagina {uri.AbsoluteUri}.";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Impossibile aprire il browser: {SecretRedactor.Redact(ex.Message, null)}";
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }

    private (bool Installed, string? EntryScriptPath, string? Version, string Source) DetectN8nInstall()
    {
        (string Root, string Label)[] candidates = BuildCandidateRoots();
        foreach ((string pkgDir, string label) in candidates)
        {
            string pkgJsonPath = Path.Combine(pkgDir, "package.json");
            string binScript = Path.Combine(pkgDir, "bin", "n8n");
            if (File.Exists(binScript))
            {
                return (true, binScript, ReadPackageVersion(pkgJsonPath), label);
            }

            string binJs = Path.Combine(pkgDir, "bin", "n8n.js");
            if (File.Exists(binJs))
            {
                return (true, binJs, ReadPackageVersion(pkgJsonPath), label);
            }
        }

        return (false, null, null, "none");
    }

    private (string Root, string Label)[] BuildCandidateRoots()
    {
        var list = new List<(string, string)>
        {
            (Path.Combine(_bundledDirectory, "node_modules", "n8n"), "preinstallato con Grail"),
            (Path.Combine(_runtimeDirectory, "node_modules", "n8n"), "installato in Grail")
        };

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(appData))
        {
            list.Add((Path.Combine(appData, "npm", "node_modules", "n8n"), "globale npm"));
        }

        return [.. list];
    }

    private static string? ReadPackageVersion(string packageJsonPath)
    {
        if (!File.Exists(packageJsonPath))
        {
            return null;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(packageJsonPath, Encoding.UTF8));
            if (doc.RootElement.TryGetProperty("version", out JsonElement v) && v.ValueKind == JsonValueKind.String)
            {
                return v.GetString()?.Trim();
            }
        }
        catch
        {
            // Ignore malformed metadata.
        }

        return null;
    }

    private static string? FindNodeExecutable()
    {
        string? onPath = FindOnPath("node.exe");
        if (!string.IsNullOrWhiteSpace(onPath))
        {
            return onPath;
        }

        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string[] fallbacks =
        [
            Path.Combine(programFiles, "nodejs", "node.exe"),
            Path.Combine(programFiles, "Microsoft Visual Studio", "18", "Community", "MSBuild", "Microsoft", "VisualStudio", "NodeJs", "node.exe"),
            Path.Combine(programFiles, "Microsoft Visual Studio", "2022", "Community", "MSBuild", "Microsoft", "VisualStudio", "NodeJs", "node.exe")
        ];

        return fallbacks.FirstOrDefault(File.Exists);
    }

    private static string? FindNpmScript(string nodeExecutablePath, string scriptFileName)
    {
        string? nodeDir = Path.GetDirectoryName(nodeExecutablePath);
        if (string.IsNullOrWhiteSpace(nodeDir))
        {
            return null;
        }

        string candidate = Path.Combine(nodeDir, "node_modules", "npm", "bin", scriptFileName);
        return File.Exists(candidate) ? candidate : null;
    }

    private static string? FindOnPath(string exeName)
    {
        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (string rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string dir = rawDir.Trim('"');
            if (string.IsNullOrWhiteSpace(dir))
            {
                continue;
            }

            try
            {
                string candidate = Path.Combine(dir, exeName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch
            {
                // Ignore invalid PATH entry.
            }
        }

        return null;
    }

    private static string? ReadNodeVersion(string nodeExecutablePath)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = nodeExecutablePath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-v");

            using var p = Process.Start(psi);
            if (p is null)
            {
                return null;
            }

            if (!p.WaitForExit(3000))
            {
                TryKillProcessTree(p);
                return null;
            }

            string output = p.StandardOutput.ReadToEnd().Trim();
            return string.IsNullOrWhiteSpace(output) ? null : output;
        }
        catch
        {
            return null;
        }
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Ignore teardown race.
        }
    }
}
