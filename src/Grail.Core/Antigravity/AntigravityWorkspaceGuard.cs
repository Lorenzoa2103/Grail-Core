namespace Grail.Core.Antigravity;

public sealed record AntigravityValidationResult(
    bool IsValid,
    AntigravityCliOutcome FailureOutcome,
    string? ErrorMessage,
    string? CanonicalExecutablePath,
    string? CanonicalWorkspaceRoot,
    string? CanonicalWorkingDirectory,
    string? SanitizedPrompt,
    IReadOnlyList<string> Arguments);

/// <summary>
/// Strict fail-closed validator for Antigravity CLI (agy) invocations:
/// enforces explicit executable allowlist (no shells), workspace allowlist,
/// project-directory confinement (including symlink/junction checks), and typed non-shell arguments.
/// </summary>
public sealed class AntigravityWorkspaceGuard
{
    public static readonly IReadOnlySet<string> DefaultAllowedExecutableNames =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "agy.exe",
            "agy"
        };

    private static readonly IReadOnlySet<string> ForbiddenShellNames =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "cmd.exe",
            "cmd",
            "powershell.exe",
            "powershell",
            "pwsh.exe",
            "pwsh",
            "bash.exe",
            "bash",
            "sh.exe",
            "sh",
            "wsl.exe",
            "wsl",
            "wscript.exe",
            "cscript.exe",
            "mshta.exe",
            "rundll32.exe"
        };

    private readonly IReadOnlySet<string> _allowedExecutableNames;
    private readonly StringComparison _pathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    public AntigravityWorkspaceGuard(IReadOnlySet<string>? allowedExecutableNames = null)
    {
        _allowedExecutableNames = allowedExecutableNames is { Count: > 0 }
            ? new HashSet<string>(allowedExecutableNames, StringComparer.OrdinalIgnoreCase)
            : DefaultAllowedExecutableNames;
    }

    public AntigravityValidationResult Validate(AntigravityCliSettings settings, AntigravityCliRequest request)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(request);

        if (!TryValidateExecutable(settings.ExecutablePath, out string canonicalExe, out string? exeError))
        {
            return Fail(AntigravityCliOutcome.BlockedExecutableNotAllowed, exeError!);
        }

        if (!TryValidateWorkspace(
                settings.EffectiveAllowedWorkspaces,
                request.WorkspacePath,
                request.WorkingSubdirectory,
                out string canonicalWorkspaceRoot,
                out string canonicalWorkingDir,
                out string? workspaceError))
        {
            return Fail(AntigravityCliOutcome.BlockedWorkspaceNotAllowed, workspaceError!);
        }

        if (!TryValidatePrompt(request.Prompt, out string cleanPrompt, out string? promptError))
        {
            return Fail(AntigravityCliOutcome.BlockedInvalidArguments, promptError!);
        }

        if (!Enum.IsDefined(request.Mode))
        {
            return Fail(AntigravityCliOutcome.BlockedInvalidArguments, "Modalità Antigravity CLI non valida.");
        }

        string modeFlag = request.Mode == AntigravityTaskMode.Ask ? "plan" : "accept-edits";

        // Arguments are passed strictly via ProcessStartInfo.ArgumentList (never a concatenated shell command line).
        IReadOnlyList<string> args =
        [
            "--print",
            cleanPrompt,
            "--add-dir",
            canonicalWorkingDir,
            "--mode",
            modeFlag
        ];

        return new AntigravityValidationResult(
            IsValid: true,
            FailureOutcome: AntigravityCliOutcome.Succeeded,
            ErrorMessage: null,
            CanonicalExecutablePath: canonicalExe,
            CanonicalWorkspaceRoot: canonicalWorkspaceRoot,
            CanonicalWorkingDirectory: canonicalWorkingDir,
            SanitizedPrompt: cleanPrompt,
            Arguments: args);
    }

    /// <summary>
    /// Task 70 — argomenti ponte: `agy -p &lt;prompt&gt; --output-format stream-json`
    /// (headless ufficiale, eventi NDJSON, niente app grafica), continuazione con
    /// `--conversation &lt;id&gt;` oppure `--continue`, `--mode plan|accept-edits`,
    /// `--print-timeout`. Stesse allowlist eseguibile/workspace di <see cref="Validate"/>.
    /// </summary>
    public AntigravityValidationResult ValidateBridge(
        AntigravityCliSettings settings,
        AntigravityCliRequest request,
        string? conversationId,
        bool continueLatest,
        int timeoutSeconds)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(request);

        if (!TryValidateExecutable(settings.ExecutablePath, out string canonicalExe, out string? exeError))
        {
            return Fail(AntigravityCliOutcome.BlockedExecutableNotAllowed, exeError!);
        }

        if (!TryValidateWorkspace(
                settings.EffectiveAllowedWorkspaces,
                request.WorkspacePath,
                request.WorkingSubdirectory,
                out string canonicalWorkspaceRoot,
                out string canonicalWorkingDir,
                out string? workspaceError))
        {
            return Fail(AntigravityCliOutcome.BlockedWorkspaceNotAllowed, workspaceError!);
        }

        if (!TryValidatePrompt(request.Prompt, out string cleanPrompt, out string? promptError))
        {
            return Fail(AntigravityCliOutcome.BlockedInvalidArguments, promptError!);
        }

        if (!Enum.IsDefined(request.Mode))
        {
            return Fail(AntigravityCliOutcome.BlockedInvalidArguments, "Modalità Antigravity CLI non valida.");
        }

        string cleanConversationId = (conversationId ?? string.Empty).Trim();
        if (cleanConversationId.Length > 0 && !IsValidConversationId(cleanConversationId))
        {
            return Fail(
                AntigravityCliOutcome.BlockedInvalidArguments,
                "conversation_id non valido: attesi solo lettere, cifre, '-' e '_' (max 128 caratteri).");
        }

        int cleanTimeout = Math.Clamp(
            timeoutSeconds,
            AntigravityCliDefaults.MinTimeoutSeconds,
            AntigravityCliDefaults.MaxTimeoutSeconds);
        string modeFlag = request.Mode == AntigravityTaskMode.Ask ? "plan" : "accept-edits";

        var args = new List<string>
        {
            "-p",
            cleanPrompt,
            "--output-format",
            "stream-json",
            "--add-dir",
            canonicalWorkingDir,
            "--mode",
            modeFlag,
            "--print-timeout",
            $"{cleanTimeout}s"
        };

        if (cleanConversationId.Length > 0)
        {
            args.Add("--conversation");
            args.Add(cleanConversationId);
        }
        else if (continueLatest)
        {
            args.Add("--continue");
        }

        return new AntigravityValidationResult(
            IsValid: true,
            FailureOutcome: AntigravityCliOutcome.Succeeded,
            ErrorMessage: null,
            CanonicalExecutablePath: canonicalExe,
            CanonicalWorkspaceRoot: canonicalWorkspaceRoot,
            CanonicalWorkingDirectory: canonicalWorkingDir,
            SanitizedPrompt: cleanPrompt,
            Arguments: args);
    }

    public static bool IsValidConversationId(string? conversationId)
    {
        string trimmed = (conversationId ?? string.Empty).Trim();
        return trimmed.Length is > 0 and <= 128 &&
               trimmed.All(static ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.');
    }

    public bool TryValidateExecutable(string? configuredPath, out string canonicalPath, out string? error)
    {
        canonicalPath = string.Empty;
        error = null;

        string trimmed = (configuredPath ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            error = "Eseguibile Antigravity CLI (agy) non configurato. Configura un percorso assoluto in allowlist.";
            return false;
        }

        if (ContainsControlChars(trimmed))
        {
            error = "Percorso eseguibile non valido (caratteri di controllo non consentiti).";
            return false;
        }

        if (!Path.IsPathFullyQualified(trimmed))
        {
            error = "L'eseguibile Antigravity CLI deve essere un percorso assoluto esplicito, mai un comando risolto via PATH.";
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(trimmed);
        }
        catch (Exception)
        {
            error = "Percorso eseguibile Antigravity CLI non valido.";
            return false;
        }

        string fileName = Path.GetFileName(fullPath);
        if (ForbiddenShellNames.Contains(fileName) || !_allowedExecutableNames.Contains(fileName))
        {
            error = $"Eseguibile '{fileName}' non consentito dalla allowlist Antigravity CLI.";
            return false;
        }

        if (!File.Exists(fullPath))
        {
            error = "Eseguibile Antigravity CLI configurato non trovato su disco.";
            return false;
        }

        // If the configured executable is a symlink, verify its final target is also allowed and not a shell.
        try
        {
            var fileInfo = new FileInfo(fullPath);
            FileSystemInfo? target = fileInfo.ResolveLinkTarget(returnFinalTarget: true);
            if (target is not null)
            {
                string targetName = Path.GetFileName(target.FullName);
                if (ForbiddenShellNames.Contains(targetName) || !_allowedExecutableNames.Contains(targetName))
                {
                    error = "Il collegamento simbolico dell'eseguibile punta a un binario non consentito.";
                    return false;
                }

                fullPath = Path.GetFullPath(target.FullName);
            }
        }
        catch (Exception)
        {
            error = "Impossibile verificare l'integrità del binario Antigravity CLI.";
            return false;
        }

        canonicalPath = fullPath;
        return true;
    }

    public bool TryValidateWorkspace(
        IReadOnlyList<string> allowedWorkspaces,
        string? requestedWorkspace,
        string? workingSubdirectory,
        out string canonicalWorkspaceRoot,
        out string canonicalWorkingDir,
        out string? error)
    {
        canonicalWorkspaceRoot = string.Empty;
        canonicalWorkingDir = string.Empty;
        error = null;

        if (allowedWorkspaces.Count == 0)
        {
            error = "Nessun workspace di progetto configurato nella allowlist Antigravity CLI.";
            return false;
        }

        string rawWorkspace = (requestedWorkspace ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(rawWorkspace) || ContainsControlChars(rawWorkspace) || !Path.IsPathFullyQualified(rawWorkspace))
        {
            error = "Il workspace richiesto deve essere un percorso assoluto valido presente nella allowlist.";
            return false;
        }

        string normalizedRequested;
        try
        {
            normalizedRequested = NormalizeDirectoryPath(rawWorkspace);
        }
        catch (Exception)
        {
            error = "Percorso workspace non valido.";
            return false;
        }

        if (!Directory.Exists(normalizedRequested))
        {
            error = "La cartella workspace indicata non esiste.";
            return false;
        }

        string? matchedAllowedRoot = null;
        foreach (string allowed in allowedWorkspaces)
        {
            string trimmedAllowed = (allowed ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(trimmedAllowed) || !Path.IsPathFullyQualified(trimmedAllowed))
            {
                continue;
            }

            string normalizedAllowed;
            try
            {
                normalizedAllowed = NormalizeDirectoryPath(trimmedAllowed);
            }
            catch (Exception)
            {
                continue;
            }

            if (!Directory.Exists(normalizedAllowed))
            {
                continue;
            }

            if (IsSameOrSubdirectory(normalizedRequested, normalizedAllowed))
            {
                matchedAllowedRoot = normalizedAllowed;
                break;
            }
        }

        if (matchedAllowedRoot is null)
        {
            error = "Workspace non consentito: è permesso lavorare esclusivamente dentro una cartella di progetto in allowlist.";
            return false;
        }

        string targetWorkingDir = normalizedRequested;
        string rawSubdir = (workingSubdirectory ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(rawSubdir))
        {
            if (rawSubdir.Length > AntigravityCliDefaults.MaxSubdirectoryLength ||
                ContainsControlChars(rawSubdir) ||
                Path.IsPathRooted(rawSubdir) ||
                rawSubdir.Contains(':', StringComparison.Ordinal))
            {
                error = "Sottocartella di lavoro non valida: deve essere un percorso relativo interno al progetto.";
                return false;
            }

            string[] segments = rawSubdir.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            if (segments.Any(static s => s is "." or ".."))
            {
                error = "Sottocartella di lavoro non valida: segmenti '.' o '..' non consentiti.";
                return false;
            }

            try
            {
                targetWorkingDir = NormalizeDirectoryPath(Path.Combine(normalizedRequested, rawSubdir));
            }
            catch (Exception)
            {
                error = "Sottocartella di lavoro non valida.";
                return false;
            }

            if (!IsSameOrSubdirectory(targetWorkingDir, matchedAllowedRoot))
            {
                error = "Sottocartella fuori dal confine del progetto consentito.";
                return false;
            }

            if (!Directory.Exists(targetWorkingDir))
            {
                error = "La sottocartella di lavoro indicata non esiste dentro il progetto.";
                return false;
            }
        }

        // Prevent symlink/junction escape outside the allowed project root.
        if (!VerifyNoReparseEscape(targetWorkingDir, matchedAllowedRoot))
        {
            error = "Rilevato collegamento simbolico/junction fuori dalla cartella di progetto consentita.";
            return false;
        }

        canonicalWorkspaceRoot = matchedAllowedRoot;
        canonicalWorkingDir = targetWorkingDir;
        return true;
    }

    private static bool TryValidatePrompt(string? prompt, out string cleanPrompt, out string? error)
    {
        cleanPrompt = string.Empty;
        error = null;

        string trimmed = (prompt ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            error = "Il prompt per Antigravity CLI non può essere vuoto.";
            return false;
        }

        if (trimmed.Length > AntigravityCliDefaults.MaxPromptLength)
        {
            error = $"Il prompt supera la lunghezza massima consentita ({AntigravityCliDefaults.MaxPromptLength} caratteri).";
            return false;
        }

        if (trimmed.Contains('\0', StringComparison.Ordinal))
        {
            error = "Il prompt contiene caratteri null non consentiti.";
            return false;
        }

        cleanPrompt = trimmed;
        return true;
    }

    private bool VerifyNoReparseEscape(string directoryPath, string allowedRoot)
    {
        try
        {
            string resolvedAllowedRoot = ResolveFinalDirectoryPath(allowedRoot);
            string resolvedTarget = ResolveFinalDirectoryPath(directoryPath);
            if (!IsSameOrSubdirectory(resolvedTarget, resolvedAllowedRoot))
            {
                return false;
            }

            // Walk every directory component between target and allowedRoot to ensure no intermediate reparse point escapes.
            var current = new DirectoryInfo(directoryPath);
            while (current is not null)
            {
                string currentNormalized = NormalizeDirectoryPath(current.FullName);
                string resolvedCurrent = ResolveFinalDirectoryPath(currentNormalized);
                if (!IsSameOrSubdirectory(resolvedCurrent, resolvedAllowedRoot))
                {
                    return false;
                }

                if (string.Equals(currentNormalized, allowedRoot, _pathComparison))
                {
                    break;
                }

                current = current.Parent;
            }

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string ResolveFinalDirectoryPath(string path)
    {
        var info = new DirectoryInfo(path);
        FileSystemInfo? target = info.ResolveLinkTarget(returnFinalTarget: true);
        return NormalizeDirectoryPath(target?.FullName ?? info.FullName);
    }

    private bool IsSameOrSubdirectory(string candidate, string root)
    {
        if (string.Equals(candidate, root, _pathComparison))
        {
            return true;
        }

        string rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return candidate.StartsWith(rootWithSeparator, _pathComparison);
    }

    private static string NormalizeDirectoryPath(string path)
    {
        string full = Path.GetFullPath(path);
        string root = Path.GetPathRoot(full) ?? string.Empty;
        return full.Length > root.Length
            ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : full;
    }

    private static bool ContainsControlChars(string value)
    {
        foreach (char ch in value)
        {
            if (char.IsControl(ch))
            {
                return true;
            }
        }

        return false;
    }

    private static AntigravityValidationResult Fail(AntigravityCliOutcome outcome, string error) =>
        new(
            IsValid: false,
            FailureOutcome: outcome,
            ErrorMessage: error,
            CanonicalExecutablePath: null,
            CanonicalWorkspaceRoot: null,
            CanonicalWorkingDirectory: null,
            SanitizedPrompt: null,
            Arguments: []);
}
