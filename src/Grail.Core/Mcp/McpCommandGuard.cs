using System.Text.RegularExpressions;

namespace Grail.Core.Mcp;

public sealed record McpCommandValidationResult(
    bool IsValid,
    string ResolvedCommand,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory,
    string? ErrorMessage,
    // Runtime-only child-process environment (e.g. Playwright extension token).
    // Never persisted in MCP config JSON, never in arguments or logs.
    IReadOnlyDictionary<string, string>? EnvironmentVariables = null)
{
    public IReadOnlyDictionary<string, string> SafeEnvironmentVariables =>
        EnvironmentVariables ?? new Dictionary<string, string>();
}

/// <summary>
/// Strict fail-closed validator for local stdio MCP server commands.
/// - Blocks all known shell interpreters unconditionally (no free shell).
/// - Requires the executable to appear in the user's explicit allowlist (empty by default).
/// - Validates typed arguments (no control characters, bounded count/length).
/// </summary>
public static partial class McpCommandGuard
{
    private static readonly HashSet<string> ForbiddenShellNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "cmd.exe",
        "powershell", "powershell.exe",
        "pwsh", "pwsh.exe",
        "bash", "bash.exe",
        "sh", "sh.exe",
        "wsl", "wsl.exe",
        "wscript", "wscript.exe",
        "cscript", "cscript.exe",
        "mshta", "mshta.exe",
        "rundll32", "rundll32.exe",
        "conhost", "conhost.exe"
    };

    public static bool IsValidServerId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && ValidIdRegex().IsMatch(id.Trim());

    public static string NormalizeServerId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string cleaned = InvalidIdCharsRegex().Replace(raw.Trim().ToLowerInvariant(), "-").Trim('-');
        return cleaned.Length > 40 ? cleaned[..40].Trim('-') : cleaned;
    }

    public static McpCommandValidationResult Validate(McpServerConfig server, IReadOnlyCollection<string> allowedCommands)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(allowedCommands);

        if (!IsValidServerId(server.Id))
        {
            return Fail("ID server MCP non valido (usa solo lettere minuscole, numeri, '-' o '_').");
        }

        string rawCmd = (server.Command ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(rawCmd))
        {
            return Fail("Specifica un eseguibile per il server MCP.");
        }

        if (ContainsControlChars(rawCmd) || rawCmd.Contains('\0'))
        {
            return Fail("Il comando contiene caratteri non consentiti.");
        }

        string fileName = Path.GetFileName(rawCmd);
        string fileNameNoExt = Path.GetFileNameWithoutExtension(rawCmd);
        if (ForbiddenShellNames.Contains(fileName) || ForbiddenShellNames.Contains(fileNameNoExt))
        {
            return Fail($"Eseguibile '{fileName}' bloccato: le shell libere non sono consentite.");
        }

        if (allowedCommands.Count == 0)
        {
            return Fail("Allowlist comandi MCP vuota: aggiungi esplicitamente il comando consentito prima di connettere.");
        }

        string resolvedCmd;
        if (Path.IsPathRooted(rawCmd))
        {
            try
            {
                resolvedCmd = Path.GetFullPath(rawCmd);
            }
            catch
            {
                return Fail("Percorso eseguibile non valido.");
            }
        }
        else
        {
            if (rawCmd.Contains(Path.DirectorySeparatorChar) || rawCmd.Contains(Path.AltDirectorySeparatorChar) || rawCmd.Contains("..", StringComparison.Ordinal))
            {
                return Fail("Usa un percorso assoluto oppure il solo nome dell'eseguibile in allowlist.");
            }

            resolvedCmd = rawCmd;
        }

        bool isAllowed = false;
        foreach (string entry in allowedCommands)
        {
            string trimmed = entry.Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;

            if (Path.IsPathRooted(trimmed))
            {
                try
                {
                    string normEntry = Path.GetFullPath(trimmed);
                    if (string.Equals(normEntry, resolvedCmd, StringComparison.OrdinalIgnoreCase))
                    {
                        isAllowed = true;
                        break;
                    }
                }
                catch
                {
                    // Ignore malformed allowlist entry.
                }
            }
            else
            {
                if (string.Equals(trimmed, fileName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(trimmed, fileNameNoExt, StringComparison.OrdinalIgnoreCase))
                {
                    isAllowed = true;
                    break;
                }
            }
        }

        if (!isAllowed)
        {
            return Fail($"Comando '{fileName}' non presente nell'allowlist dei comandi MCP consentiti.");
        }

        IReadOnlyList<string> rawArgs = server.SafeArguments;
        if (rawArgs.Count > McpClientDefaults.MaxArgumentsCount)
        {
            return Fail($"Troppi argomenti (massimo {McpClientDefaults.MaxArgumentsCount}).");
        }

        var cleanArgs = new List<string>(rawArgs.Count);
        foreach (string arg in rawArgs)
        {
            if (arg is null) continue;
            if (arg.Length > McpClientDefaults.MaxArgumentLength)
            {
                return Fail($"Un argomento supera il limite di {McpClientDefaults.MaxArgumentLength} caratteri.");
            }

            if (ContainsControlChars(arg))
            {
                return Fail("Gli argomenti non possono contenere caratteri di controllo.");
            }

            cleanArgs.Add(arg);
        }

        string? workDir = null;
        if (!string.IsNullOrWhiteSpace(server.WorkingDirectory))
        {
            try
            {
                string fullDir = Path.GetFullPath(server.WorkingDirectory.Trim());
                if (!Directory.Exists(fullDir))
                {
                    return Fail("La cartella di lavoro configurata non esiste.");
                }

                workDir = fullDir;
            }
            catch
            {
                return Fail("Cartella di lavoro non valida.");
            }
        }

        return new McpCommandValidationResult(true, resolvedCmd, cleanArgs, workDir, null);
    }

    private static bool ContainsControlChars(string value)
    {
        foreach (char c in value)
        {
            if (char.IsControl(c))
            {
                return true;
            }
        }

        return false;
    }

    private static McpCommandValidationResult Fail(string error) =>
        new(false, string.Empty, [], null, error);

    [GeneratedRegex(@"^[a-z0-9][a-z0-9_-]{0,39}$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidIdRegex();

    [GeneratedRegex(@"[^a-z0-9_-]+", RegexOptions.CultureInvariant)]
    private static partial Regex InvalidIdCharsRegex();
}

