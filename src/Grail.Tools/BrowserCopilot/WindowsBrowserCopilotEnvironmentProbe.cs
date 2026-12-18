using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Grail.Core.BrowserCopilot;
using Grail.Core.Security;
using Grail.Core.Web;
using Grail.Tools.Web;

namespace Grail.Tools.BrowserCopilot;

/// <summary>
/// Windows environment inspector and assisted installer for official Microsoft Playwright MCP
/// (<c>@playwright/mcp --extension</c>) and the Playwright MCP Bridge browser extension.
/// Never invokes a free shell (<c>UseShellExecute = false</c>, <c>ArgumentList</c> only),
/// never reads browser cookies/history/passwords, and always reports installation status honestly.
/// </summary>
public sealed class WindowsBrowserCopilotEnvironmentProbe : IBrowserCopilotEnvironmentProbe
{
    private readonly string _runtimeDirectory;
    private readonly IBrowserLauncher _browserLauncher;

    public WindowsBrowserCopilotEnvironmentProbe(
        string? runtimeDirectory = null,
        IBrowserLauncher? browserLauncher = null)
    {
        _runtimeDirectory = string.IsNullOrWhiteSpace(runtimeDirectory)
            ? BrowserCopilotDefaults.GetDefaultRuntimeDirectory()
            : runtimeDirectory;
        _browserLauncher = browserLauncher ?? new WindowsBrowserLauncher();
    }

    public BrowserEnvironmentStatus InspectEnvironment(string? authorizedDownloadFolder = null, string? profileDirName = null)
    {
        string? nodePath = FindNodeExecutable();
        bool nodeInstalled = !string.IsNullOrWhiteSpace(nodePath);
        string? nodeVersion = nodeInstalled ? ReadNodeVersion(nodePath!) : null;
        string? npmCliPath = nodeInstalled ? FindNpmScript(nodePath!, "npm-cli.js") : null;
        string? npxCliPath = nodeInstalled ? FindNpmScript(nodePath!, "npx-cli.js") : null;

        (bool mcpInstalled, string? cliPath, string? mcpVersion) = DetectPlaywrightMcpInstall();
        IReadOnlyList<string> browsersWithExtension = DetectPlaywrightExtensionBrowsers();
        bool extInstalled = browsersWithExtension.Count > 0;

        string cmdPreview = BuildExactCommandPreview(
            nodePath,
            cliPath,
            npxCliPath,
            authorizedDownloadFolder,
            profileDirName);

        BrowserCopilotReadinessState readiness;
        string honestSummary;
        if (!nodeInstalled)
        {
            readiness = BrowserCopilotReadinessState.MissingNode;
            honestSummary = "Node.js non è installato su questo PC. Installa Node.js (gratuito) per poter avviare Playwright MCP ufficiale.";
        }
        else if (!mcpInstalled)
        {
            readiness = BrowserCopilotReadinessState.MissingPlaywrightMcp;
            honestSummary = $"Node.js trovato ({nodeVersion ?? "presente"}), ma il pacchetto ufficiale Microsoft @playwright/mcp non è ancora installato in Grail. Premi \"Installa Playwright MCP\".";
        }
        else if (!extInstalled)
        {
            readiness = BrowserCopilotReadinessState.MissingExtension;
            honestSummary = $"Playwright MCP ufficiale ({mcpVersion ?? "installato"}) pronto, ma l'estensione \"Playwright MCP Bridge\" non è rilevata su Chrome o Edge. Installala dal Chrome Web Store per usare il tuo browser già loggato.";
        }
        else
        {
            readiness = BrowserCopilotReadinessState.ReadyToConnect;
            honestSummary = $"Tutto pronto: Node.js {nodeVersion ?? string.Empty}, @playwright/mcp {mcpVersion ?? string.Empty} ed estensione rilevata su {string.Join(", ", browsersWithExtension)}.";
        }

        return new BrowserEnvironmentStatus(
            NodeInstalled: nodeInstalled,
            NodeExecutablePath: nodePath,
            NodeVersion: nodeVersion,
            NpmCliScriptPath: npmCliPath,
            NpxCliScriptPath: npxCliPath,
            PlaywrightMcpInstalled: mcpInstalled,
            PlaywrightMcpCliPath: cliPath,
            PlaywrightMcpVersion: mcpVersion,
            ExtensionInstalled: extInstalled,
            DetectedBrowsers: browsersWithExtension,
            ReadinessState: readiness,
            HonestStatusSummary: honestSummary.Trim(),
            ExactMcpCommandPreview: cmdPreview);
    }

    public async Task<BrowserInstallResult> InstallPlaywrightMcpAsync(CancellationToken cancellationToken = default)
    {
        string? nodePath = FindNodeExecutable();
        if (string.IsNullOrWhiteSpace(nodePath))
        {
            return new BrowserInstallResult(false, null, null,
                "Node.js non trovato su questo PC. Installa prima Node.js dal sito ufficiale.");
        }

        string? npmCliPath = FindNpmScript(nodePath, "npm-cli.js");
        if (string.IsNullOrWhiteSpace(npmCliPath))
        {
            return new BrowserInstallResult(false, null, null,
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
        psi.ArgumentList.Add(BrowserCopilotDefaults.OfficialPackageSpec);

        string exactCmd = $"\"{nodePath}\" \"{npmCliPath}\" install --prefix \"{_runtimeDirectory}\" --no-audit --no-fund {BrowserCopilotDefaults.OfficialPackageSpec}";

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
            {
                return new BrowserInstallResult(false, null, null, "Impossibile avviare npm per installare @playwright/mcp.", exactCmd);
            }

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            _ = await stdoutTask.ConfigureAwait(false);
            string stderr = await stderrTask.ConfigureAwait(false);

            if (process.ExitCode != 0)
            {
                string safeErr = SecretRedactor.Redact(stderr, null);
                if (safeErr.Length > 260) safeErr = safeErr[..260] + "…";
                return new BrowserInstallResult(false, null, null,
                    $"Installazione @playwright/mcp fallita (codice {process.ExitCode}): {safeErr}",
                    exactCmd);
            }

            (bool installed, string? cliPath, string? version) = DetectPlaywrightMcpInstall();
            if (!installed || string.IsNullOrWhiteSpace(cliPath))
            {
                return new BrowserInstallResult(false, null, null,
                    "npm ha terminato senza errori ma cli.js di @playwright/mcp non è stato trovato nella cartella locale.",
                    exactCmd);
            }

            return new BrowserInstallResult(
                true,
                version,
                cliPath,
                $"Pacchetto ufficiale Microsoft @playwright/mcp {version ?? "latest"} installato con successo.",
                exactCmd);
        }
        catch (OperationCanceledException)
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

            throw;
        }
        catch (Exception ex)
        {
            return new BrowserInstallResult(false, null, null,
                $"Errore durante l'installazione di @playwright/mcp: {SecretRedactor.Redact(ex.Message, null)}",
                exactCmd);
        }
    }

    public bool TryOpenOfficialExtensionStore(out string message)
    {
        try
        {
            _browserLauncher.OpenUrl(BrowserCopilotDefaults.OfficialExtensionStoreUrl);
            message = "Aperta la pagina ufficiale di Playwright MCP Bridge sul Chrome Web Store. Installa l'estensione su Chrome o Edge e poi premi \"Aggiorna stato\".";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Impossibile aprire la pagina dell'estensione nel browser: {SecretRedactor.Redact(ex.Message, null)}";
            return false;
        }
    }

    public bool TryOpenOfficialNodeDownload(out string message)
    {
        try
        {
            _browserLauncher.OpenUrl(BrowserCopilotDefaults.OfficialNodeDownloadUrl);
            message = "Aperto il sito ufficiale di Node.js. Dopo l'installazione riapri Grail o premi \"Aggiorna stato\".";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Impossibile aprire nodejs.org nel browser: {SecretRedactor.Redact(ex.Message, null)}";
            return false;
        }
    }

    private (bool Installed, string? CliPath, string? Version) DetectPlaywrightMcpInstall()
    {
        var candidateRoots = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "runtime", "playwright-mcp", "node_modules", "@playwright", "mcp"),
            Path.Combine(_runtimeDirectory, "node_modules", "@playwright", "mcp")
        };

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(appData))
        {
            candidateRoots.Add(Path.Combine(appData, "npm", "node_modules", "@playwright", "mcp"));
        }

        foreach (string pkgDir in candidateRoots)
        {
            string cliPath = Path.Combine(pkgDir, "cli.js");
            string pkgJsonPath = Path.Combine(pkgDir, "package.json");
            if (File.Exists(cliPath))
            {
                string? version = ReadPackageVersion(pkgJsonPath);
                return (true, cliPath, version);
            }
        }

        return (false, null, null);
    }

    private static string? ReadPackageVersion(string packageJsonPath)
    {
        if (!File.Exists(packageJsonPath))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(packageJsonPath, Encoding.UTF8);
            using JsonDocument doc = JsonDocument.Parse(json);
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

    private static IReadOnlyList<string> DetectPlaywrightExtensionBrowsers()
    {
        var detected = new List<string>();
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            return detected;
        }

        (string BrowserName, string UserDataPath)[] candidates =
        [
            ("Google Chrome", Path.Combine(localAppData, "Google", "Chrome", "User Data")),
            ("Microsoft Edge", Path.Combine(localAppData, "Microsoft", "Edge", "User Data")),
            ("Brave", Path.Combine(localAppData, "BraveSoftware", "Brave-Browser", "User Data"))
        ];

        foreach ((string browserName, string userDataPath) in candidates)
        {
            if (HasExtensionDirectory(userDataPath, BrowserCopilotDefaults.OfficialExtensionId))
            {
                detected.Add(browserName);
            }
        }

        return detected;
    }

    private static bool HasExtensionDirectory(string userDataRoot, string extensionId)
    {
        if (!Directory.Exists(userDataRoot))
        {
            return false;
        }

        try
        {
            foreach (string profileDir in Directory.EnumerateDirectories(userDataRoot))
            {
                string folderName = Path.GetFileName(profileDir);
                if (!string.Equals(folderName, "Default", StringComparison.OrdinalIgnoreCase) &&
                    !folderName.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string extDir = Path.Combine(profileDir, "Extensions", extensionId);
                if (Directory.Exists(extDir))
                {
                    return true;
                }
            }
        }
        catch
        {
            // Read-only best-effort check; never fail or read sensitive browser files.
        }

        return false;
    }

    private static string? FindNodeExecutable()
    {
        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (string rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string dir = rawDir.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(dir)) continue;
            string candidate = Path.Combine(dir, "node.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string[] fallbacks =
        [
            Path.Combine(programFiles, "nodejs", "node.exe"),
            Path.Combine(programFiles, "Microsoft Visual Studio", "18", "Community", "MSBuild", "Microsoft", "VisualStudio", "NodeJs", "node.exe"),
            Path.Combine(programFiles, "Microsoft Visual Studio", "2022", "Community", "MSBuild", "Microsoft", "VisualStudio", "NodeJs", "node.exe")
        ];

        foreach (string path in fallbacks)
        {
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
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
            if (p is null) return null;
            if (!p.WaitForExit(3000))
            {
                try { p.Kill(); } catch { }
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

    private static string BuildExactCommandPreview(
        string? nodePath,
        string? cliPath,
        string? npxCliPath,
        string? authorizedDownloadFolder,
        string? profileDirName)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(nodePath) && !string.IsNullOrWhiteSpace(cliPath))
        {
            parts.Add($"\"{nodePath}\"");
            parts.Add($"\"{cliPath}\"");
        }
        else if (!string.IsNullOrWhiteSpace(nodePath) && !string.IsNullOrWhiteSpace(npxCliPath))
        {
            parts.Add($"\"{nodePath}\"");
            parts.Add($"\"{npxCliPath}\"");
            parts.Add("-y");
            parts.Add(BrowserCopilotDefaults.OfficialPackageSpec);
        }
        else
        {
            parts.Add("npx");
            parts.Add("-y");
            parts.Add(BrowserCopilotDefaults.OfficialPackageSpec);
        }

        parts.Add(BrowserCopilotDefaults.OfficialExtensionFlag);
        if (!string.IsNullOrWhiteSpace(authorizedDownloadFolder))
        {
            parts.Add("--output-dir");
            parts.Add($"\"{authorizedDownloadFolder}\"");
        }

        if (!string.IsNullOrWhiteSpace(profileDirName))
        {
            parts.Add("--profile-dir-name");
            parts.Add($"\"{profileDirName}\"");
        }

        return string.Join(' ', parts);
    }
}
