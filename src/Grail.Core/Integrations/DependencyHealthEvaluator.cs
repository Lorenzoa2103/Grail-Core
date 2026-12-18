using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Grail.Core.Integrations;

public enum DependencyInstallState
{
    NotInstalled,
    InstalledOk,
    Corrupted,
    OutOfDate
}

public sealed record DependencyHealthResult(
    DependencyInstallState State,
    string? Version,
    string Reason)
{
    public bool IsInstalledAndHealthy => State == DependencyInstallState.InstalledOk;
    public bool IsBrokenOrOutdated => State is DependencyInstallState.Corrupted or DependencyInstallState.OutOfDate;
}

/// <summary>
/// Deterministic health and version evaluator for external dependencies (openWakeWord, Playwright MCP,
/// Ollama, n8n, RustDesk, Tailscale). Distinguishes clean install, missing, corrupted, and outdated/too-old.
/// </summary>
public static class DependencyHealthEvaluator
{
    public static readonly Version MinPythonVersion = new(3, 10);
    public static readonly Version MinNodeVersionForPlaywright = new(18, 0);
    public static readonly Version MinPlaywrightMcpVersion = new(0, 0, 20);
    public static readonly Version MinNodeVersionForN8n = new(18, 17);
    public static readonly Version MinN8nVersion = new(1, 0, 0);
    public static readonly Version MinOllamaVersion = new(0, 3, 0);
    public static readonly Version MinRustDeskVersion = new(1, 2, 0);
    public static readonly Version MinTailscaleVersion = new(1, 50, 0);

    public static DependencyHealthResult EvaluateBinaryTool(
        string toolName,
        string? executablePath,
        Version minVersion,
        Func<string, bool>? isValidBinary = null,
        Func<string, string?>? readVersion = null,
        string? runtimeError = null,
        string notInstalledReason = "")
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return new DependencyHealthResult(DependencyInstallState.NotInstalled, null, notInstalledReason);
        }

        Func<string, bool> binaryValidator = isValidBinary ?? IsValidWindowsPeBinary;
        if (!binaryValidator(executablePath))
        {
            return new DependencyHealthResult(
                DependencyInstallState.Corrupted,
                null,
                $"Installazione di {toolName} corrotta o eseguibile danneggiato ({Path.GetFileName(executablePath)}). Reinstalla lo strumento.");
        }

        if (!string.IsNullOrWhiteSpace(runtimeError))
        {
            return new DependencyHealthResult(
                DependencyInstallState.Corrupted,
                null,
                $"{toolName} installato ma non risponde correttamente: {runtimeError}");
        }

        string? rawVersion = (readVersion ?? ReadFileVersionString)(executablePath);
        if (TryParseVersion(rawVersion, out Version? parsed) && parsed is not null)
        {
            string normalized = FormatVersion(parsed);
            if (parsed < minVersion)
            {
                return new DependencyHealthResult(
                    DependencyInstallState.OutOfDate,
                    normalized,
                    $"Versione di {toolName} troppo vecchia o obsoleta (v{normalized}; richiesta almeno v{FormatVersion(minVersion)}).");
            }

            return new DependencyHealthResult(DependencyInstallState.InstalledOk, normalized, $"{toolName} v{normalized} pronto.");
        }

        return new DependencyHealthResult(DependencyInstallState.InstalledOk, null, $"{toolName} installato e pronto.");
    }

    public static DependencyHealthResult EvaluateNodePackageTool(
        string toolName,
        string? entryScriptPath,
        string? packageJsonPath,
        bool nodeInstalled,
        string? nodeVersionRaw,
        Version minNodeVersion,
        Version minPackageVersion,
        Func<string, bool>? fileExists = null,
        Func<string, string?>? readFileText = null,
        string notInstalledReason = "")
    {
        Func<string, bool> exists = fileExists ?? File.Exists;
        if (string.IsNullOrWhiteSpace(entryScriptPath) && string.IsNullOrWhiteSpace(packageJsonPath))
        {
            return new DependencyHealthResult(DependencyInstallState.NotInstalled, null, notInstalledReason);
        }

        if (string.IsNullOrWhiteSpace(entryScriptPath) || !exists(entryScriptPath) ||
            string.IsNullOrWhiteSpace(packageJsonPath) || !exists(packageJsonPath))
        {
            return new DependencyHealthResult(
                DependencyInstallState.Corrupted,
                null,
                $"Installazione di {toolName} incompleta o corrotta (file di avvio o package.json mancante).");
        }

        string? pkgJsonText;
        try
        {
            pkgJsonText = (readFileText ?? (p => File.ReadAllText(p, Encoding.UTF8)))(packageJsonPath);
        }
        catch
        {
            pkgJsonText = null;
        }

        if (!TryReadPackageJsonVersion(pkgJsonText, out string? rawPkgVer))
        {
            return new DependencyHealthResult(
                DependencyInstallState.Corrupted,
                null,
                $"Installazione di {toolName} corrotta (package.json non leggibile o versione assente).");
        }

        if (!nodeInstalled)
        {
            return new DependencyHealthResult(
                DependencyInstallState.Corrupted,
                rawPkgVer,
                $"{toolName} presente, ma Node.js non è disponibile per avviarlo.");
        }

        if (TryParseVersion(nodeVersionRaw, out Version? nodeVer) && nodeVer is not null && nodeVer < minNodeVersion)
        {
            return new DependencyHealthResult(
                DependencyInstallState.OutOfDate,
                rawPkgVer,
                $"Node.js troppo vecchio per {toolName} (rilevato v{FormatVersion(nodeVer)}; richiesto almeno v{FormatVersion(minNodeVersion)}).");
        }

        if (!TryParseVersion(rawPkgVer, out Version? pkgVer) || pkgVer is null)
        {
            return new DependencyHealthResult(
                DependencyInstallState.Corrupted,
                rawPkgVer,
                $"Versione di {toolName} non valida in package.json ({rawPkgVer}).");
        }

        string formattedPkg = FormatVersion(pkgVer);
        if (pkgVer < minPackageVersion)
        {
            return new DependencyHealthResult(
                DependencyInstallState.OutOfDate,
                formattedPkg,
                $"Versione di {toolName} troppo vecchia o obsoleta (v{formattedPkg}; richiesta almeno v{FormatVersion(minPackageVersion)}).");
        }

        return new DependencyHealthResult(DependencyInstallState.InstalledOk, formattedPkg, $"{toolName} v{formattedPkg} pronto.");
    }

    public static DependencyHealthResult EvaluatePythonVenvPackage(
        string toolName,
        string? pythonExePath,
        string packageFolderName,
        Version minPythonVersion,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? dirExists = null,
        Func<string, string?>? readPythonVersion = null,
        string notInstalledReason = "")
    {
        Func<string, bool> fExists = fileExists ?? File.Exists;
        Func<string, bool> dExists = dirExists ?? Directory.Exists;

        if (string.IsNullOrWhiteSpace(pythonExePath) || !fExists(pythonExePath))
        {
            return new DependencyHealthResult(DependencyInstallState.NotInstalled, null, notInstalledReason);
        }

        string? scriptsDir = Path.GetDirectoryName(pythonExePath);
        string? venvRoot = scriptsDir is null ? null : Path.GetDirectoryName(scriptsDir);
        string pyVenvCfg = venvRoot is null ? string.Empty : Path.Combine(venvRoot, "pyvenv.cfg");
        string pkgDir = venvRoot is null ? string.Empty : Path.Combine(venvRoot, "Lib", "site-packages", packageFolderName);

        if (string.IsNullOrEmpty(venvRoot) || !fExists(pyVenvCfg) || !dExists(pkgDir))
        {
            return new DependencyHealthResult(
                DependencyInstallState.Corrupted,
                null,
                $"Ambiente Python di {toolName} corrotto o incompleto (manca pyvenv.cfg o il pacchetto {packageFolderName}).");
        }

        string? pyVerRaw = readPythonVersion?.Invoke(pythonExePath) ?? TryReadPyVenvVersion(pyVenvCfg);
        if (TryParseVersion(pyVerRaw, out Version? pyVer) && pyVer is not null && pyVer < minPythonVersion)
        {
            return new DependencyHealthResult(
                DependencyInstallState.OutOfDate,
                FormatVersion(pyVer),
                $"Versione Python troppo vecchia per {toolName} (v{FormatVersion(pyVer)}; richiesta almeno v{FormatVersion(minPythonVersion)}).");
        }

        string? verLabel = pyVer is not null ? FormatVersion(pyVer) : null;
        return new DependencyHealthResult(DependencyInstallState.InstalledOk, verLabel, $"{toolName} pronto nell'ambiente Python isolato.");
    }

    public static bool IsValidWindowsPeBinary(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < 1024)
            {
                return false;
            }

            Span<byte> header = stackalloc byte[2];
            using FileStream fs = File.OpenRead(path);
            int read = fs.Read(header);
            return read == 2 && header[0] == (byte)'M' && header[1] == (byte)'Z';
        }
        catch
        {
            return false;
        }
    }

    public static bool TryParseVersion(string? raw, out Version? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string s = raw.Trim();
        int prefixIdx = 0;
        while (prefixIdx < s.Length && !char.IsAsciiDigit(s[prefixIdx]))
        {
            prefixIdx++;
        }

        if (prefixIdx >= s.Length)
        {
            return false;
        }

        s = s[prefixIdx..];
        int endIdx = 0;
        while (endIdx < s.Length && (char.IsAsciiDigit(s[endIdx]) || s[endIdx] == '.'))
        {
            endIdx++;
        }

        string numericPart = s[..endIdx].TrimEnd('.');
        if (string.IsNullOrWhiteSpace(numericPart))
        {
            return false;
        }

        if (!numericPart.Contains('.'))
        {
            numericPart += ".0";
        }

        return Version.TryParse(numericPart, out version);
    }

    public static string FormatVersion(Version v) =>
        v.Build >= 0
            ? (v.Revision >= 0 ? $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}" : $"{v.Major}.{v.Minor}.{v.Build}")
            : $"{v.Major}.{v.Minor}";

    private static string? ReadFileVersionString(string path)
    {
        try
        {
            FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(path);
            return !string.IsNullOrWhiteSpace(fvi.ProductVersion) ? fvi.ProductVersion : fvi.FileVersion;
        }
        catch
        {
            return null;
        }
    }

    private static bool TryReadPackageJsonVersion(string? json, out string? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("version", out JsonElement v) &&
                v.ValueKind == JsonValueKind.String)
            {
                version = v.GetString()?.Trim();
                return !string.IsNullOrWhiteSpace(version);
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    private static string? TryReadPyVenvVersion(string pyVenvCfgPath)
    {
        try
        {
            if (!File.Exists(pyVenvCfgPath))
            {
                return null;
            }

            foreach (string line in File.ReadLines(pyVenvCfgPath))
            {
                if (line.StartsWith("version", StringComparison.OrdinalIgnoreCase))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0 && eq + 1 < line.Length)
                    {
                        return line[(eq + 1)..].Trim();
                    }
                }
            }
        }
        catch
        {
            // Ignore unreadable pyvenv.cfg.
        }

        return null;
    }
}
