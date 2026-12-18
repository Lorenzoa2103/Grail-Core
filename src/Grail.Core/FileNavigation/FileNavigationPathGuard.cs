using System.Text.RegularExpressions;
using Grail.Core.Security;

namespace Grail.Core.FileNavigation;

public sealed record FilePathValidationResult(
    bool IsValid,
    FileNavigationOutcome FailureOutcome,
    string? ErrorMessage,
    string? CanonicalPath,
    string? MatchedAuthorizedRoot,
    bool ExistsAsDirectory,
    bool ExistsAsFile);

/// <summary>
/// Strict fail-closed path guard for read-only file navigation:
/// - confines every access strictly inside user-authorized folders
/// - blocks path traversal (..), device/UNC prefixes, control characters
/// - verifies no symlink/junction/reparse point escapes the authorized root
/// - blocks sensitive secret-bearing filenames and directories
/// </summary>
public sealed partial class FileNavigationPathGuard
{
    private readonly StringComparison _pathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private readonly Func<string, string?> _specialFolderAliasResolver;
    private readonly Func<IEnumerable<string>> _fixedDrivesProvider;

    private static readonly HashSet<string> SensitiveDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ssh",
        ".gnupg",
        ".aws",
        ".azure",
        ".kube",
        ".docker",
        "credentials",
        "secrets"
    };

    private static readonly HashSet<string> SensitiveFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".env",
        ".git-credentials",
        ".npmrc",
        ".pypirc",
        ".netrc",
        "id_rsa",
        "id_dsa",
        "id_ecdsa",
        "id_ed25519",
        "credentials.json",
        "secrets.json",
        "appsettings.secrets.json",
        "token.json",
        "client_secret.json"
    };

    private static readonly HashSet<string> SensitiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pem",
        ".key",
        ".pfx",
        ".p12",
        ".p7b",
        ".jks",
        ".kdbx",
        ".dpapi",
        ".ppk",
        ".ovpn"
    };

    private static readonly Dictionary<string, Environment.SpecialFolder> FriendlyAliases =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["documenti"] = Environment.SpecialFolder.MyDocuments,
            ["documents"] = Environment.SpecialFolder.MyDocuments,
            ["desktop"] = Environment.SpecialFolder.DesktopDirectory,
            ["immagini"] = Environment.SpecialFolder.MyPictures,
            ["pictures"] = Environment.SpecialFolder.MyPictures,
            ["musica"] = Environment.SpecialFolder.MyMusic,
            ["music"] = Environment.SpecialFolder.MyMusic,
            ["video"] = Environment.SpecialFolder.MyVideos,
            ["videos"] = Environment.SpecialFolder.MyVideos
        };

    public FileNavigationPathGuard(
        Func<string, string?>? specialFolderAliasResolver = null,
        Func<IEnumerable<string>>? fixedDrivesProvider = null)
    {
        _specialFolderAliasResolver = specialFolderAliasResolver ?? ResolveDefaultSpecialFolderAlias;
        _fixedDrivesProvider = fixedDrivesProvider ?? GetDefaultReadyFixedDriveRoots;
    }

    public FilePathValidationResult ValidatePath(
        FileNavigationSettings settings,
        string? requestedPath,
        bool requireExisting = true)
    {
        ArgumentNullException.ThrowIfNull(settings);
        IReadOnlyList<string> effective = settings.AllowAllFolders
            ? GetEffectiveRawRoots(settings)
            : settings.AllowedFolders;
        return ValidatePath(effective, requestedPath, requireExisting);
    }

    public List<string> GetExistingNormalizedRoots(FileNavigationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        IReadOnlyList<string> effective = settings.AllowAllFolders
            ? GetEffectiveRawRoots(settings)
            : settings.AllowedFolders;
        return GetExistingNormalizedRoots(effective);
    }

    private IReadOnlyList<string> GetEffectiveRawRoots(FileNavigationSettings settings)
    {
        var combined = new List<string>(settings.AllowedFolders);
        try
        {
            foreach (string driveRoot in _fixedDrivesProvider())
            {
                if (!string.IsNullOrWhiteSpace(driveRoot))
                {
                    combined.Add(driveRoot);
                }
            }
        }
        catch
        {
            // Ignore transient drive enumeration errors.
        }

        return combined;
    }

    private static IEnumerable<string> GetDefaultReadyFixedDriveRoots()
    {
        foreach (DriveInfo d in DriveInfo.GetDrives())
        {
            bool ready = false;
            string? root = null;
            try
            {
                ready = d.IsReady && d.DriveType == DriveType.Fixed;
                if (ready)
                {
                    root = d.RootDirectory.FullName;
                }
            }
            catch
            {
                ready = false;
            }

            if (ready && !string.IsNullOrWhiteSpace(root))
            {
                yield return root;
            }
        }
    }

    public FilePathValidationResult ValidatePath(
        IReadOnlyList<string> allowedFolders,
        string? requestedPath,
        bool requireExisting = true)
    {
        if (allowedFolders is null || allowedFolders.Count == 0)
        {
            return Fail(
                FileNavigationOutcome.BlockedNotAuthorized,
                "Nessuna cartella autorizzata configurata. Aggiungi almeno una cartella in Impostazioni → 5. Cartelle autorizzate.");
        }

        string raw = (requestedPath ?? string.Empty).Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Fail(FileNavigationOutcome.BlockedInvalidArguments, "Specifica il percorso di una cartella o di un file autorizzato.");
        }

        if (raw.Length > FileNavigationDefaults.MaxPathLength ||
            ContainsControlChars(raw) ||
            raw.Contains('"', StringComparison.Ordinal))
        {
            return Fail(FileNavigationOutcome.BlockedInvalidArguments, "Percorso non valido: lunghezza eccessiva o caratteri non consentiti.");
        }

        if (raw.StartsWith(@"\\", StringComparison.Ordinal) || raw.StartsWith("//", StringComparison.Ordinal))
        {
            return Fail(FileNavigationOutcome.BlockedPathTraversal, "Percorsi di rete (UNC) o prefissi di dispositivo non sono consentiti.");
        }

        // Explicitly block any traversal segment before normalization.
        string[] rawSegments = raw.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (rawSegments.Any(static s => s == ".."))
        {
            return Fail(FileNavigationOutcome.BlockedPathTraversal, "Percorso rifiutato: i segmenti di risalita ('..') non sono consentiti.");
        }

        List<string> existingRoots = GetExistingNormalizedRoots(allowedFolders);
        if (existingRoots.Count == 0)
        {
            return Fail(
                FileNavigationOutcome.BlockedNotAuthorized,
                "Nessuna delle cartelle autorizzate esiste sul disco. Controlla Impostazioni → 5. Cartelle autorizzate.");
        }

        string? resolvedCandidate = TryResolveRequestedPath(raw, existingRoots, out FileNavigationOutcome aliasErrorOutcome, out string? aliasError);
        if (resolvedCandidate is null)
        {
            return Fail(aliasErrorOutcome, aliasError ?? "Percorso fuori dalle cartelle autorizzate.");
        }

        string normalizedTarget;
        try
        {
            normalizedTarget = NormalizePath(resolvedCandidate);
        }
        catch (Exception)
        {
            return Fail(FileNavigationOutcome.BlockedInvalidArguments, "Percorso non valido.");
        }

        string? matchedRoot = FindMatchingAuthorizedRoot(normalizedTarget, existingRoots);
        if (matchedRoot is null)
        {
            return Fail(
                FileNavigationOutcome.BlockedNotAuthorized,
                "Accesso negato: il percorso richiesto è fuori dalle cartelle autorizzate. Puoi autorizzare nuove cartelle in Impostazioni → 5. Cartelle autorizzate.");
        }

        if (IsSensitivePathOrName(normalizedTarget))
        {
            return Fail(
                FileNavigationOutcome.BlockedSensitivePath,
                "Accesso negato: il percorso o il file è protetto perché può contenere segreti o credenziali.");
        }

        bool isDir = Directory.Exists(normalizedTarget);
        bool isFile = !isDir && File.Exists(normalizedTarget);

        if (requireExisting && !isDir && !isFile)
        {
            return Fail(FileNavigationOutcome.NotFound, "La cartella o il file richiesto non esiste nella posizione indicata.");
        }

        if ((isDir || isFile) && !VerifyNoReparseEscape(normalizedTarget, matchedRoot, isDir))
        {
            return Fail(
                FileNavigationOutcome.BlockedSymlinkEscape,
                "Accesso negato: rilevato un collegamento simbolico o junction che punta fuori dalle cartelle autorizzate.");
        }

        if (!isDir && !isFile && !VerifyExistingAncestorNoReparseEscape(normalizedTarget, matchedRoot))
        {
            return Fail(
                FileNavigationOutcome.BlockedSymlinkEscape,
                "Accesso negato: una cartella superiore contiene un collegamento simbolico o junction che punta fuori dalle cartelle autorizzate.");
        }

        return new FilePathValidationResult(
            IsValid: true,
            FailureOutcome: FileNavigationOutcome.Succeeded,
            ErrorMessage: null,
            CanonicalPath: normalizedTarget,
            MatchedAuthorizedRoot: matchedRoot,
            ExistsAsDirectory: isDir,
            ExistsAsFile: isFile);
    }

    public bool IsEntrySafeWithinRoot(string entryPath, string authorizedRoot, bool isDirectory)
    {
        try
        {
            string normalizedEntry = NormalizePath(entryPath);
            string normalizedRoot = NormalizePath(authorizedRoot);
            if (!IsSameOrChildPath(normalizedEntry, normalizedRoot))
            {
                return false;
            }

            return VerifyNoReparseEscape(normalizedEntry, normalizedRoot, isDirectory);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static bool IsSensitivePathOrName(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string[] segments = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        foreach (string segment in segments)
        {
            if (SensitiveDirectoryNames.Contains(segment) || SensitiveFileNames.Contains(segment))
            {
                return true;
            }

            if (segment.StartsWith(".env.", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        // Protect Grail's own local secret store directory (%LOCALAPPDATA%\Grail).
        string grailLocalData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Grail");
        if (!string.IsNullOrWhiteSpace(grailLocalData))
        {
            string normPath = path.TrimEnd('\\', '/');
            string normGrail = grailLocalData.TrimEnd('\\', '/');
            if (string.Equals(normPath, normGrail, StringComparison.OrdinalIgnoreCase) ||
                normPath.StartsWith(normGrail + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        string ext = Path.GetExtension(path);
        if (!string.IsNullOrEmpty(ext) && SensitiveExtensions.Contains(ext))
        {
            return true;
        }

        return false;
    }

    public static string RedactDisplayPath(string path, string? activeSecret = null)
    {
        if (string.IsNullOrEmpty(path))
        {
            return string.Empty;
        }

        string scrubbed = SecretRedactor.Redact(path, activeSecret);
        scrubbed = SensitivePathTokenRegex().Replace(scrubbed, SecretRedactor.Placeholder);
        return scrubbed;
    }

    public List<string> GetExistingNormalizedRoots(IReadOnlyList<string> allowedFolders)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        foreach (string raw in allowedFolders)
        {
            if (!FileNavigationConfigStore.TryNormalizeFolderCandidate(raw, out string clean, out _))
            {
                continue;
            }

            if (Directory.Exists(clean) && seen.Add(clean))
            {
                result.Add(clean);
            }
        }

        return result;
    }

    private string? TryResolveRequestedPath(
        string raw,
        List<string> existingRoots,
        out FileNavigationOutcome errorOutcome,
        out string? errorMessage)
    {
        errorOutcome = FileNavigationOutcome.BlockedNotAuthorized;
        errorMessage = null;

        if (Path.IsPathFullyQualified(raw))
        {
            return raw;
        }

        // Support friendly aliases or authorized root leaf names (e.g. "Documenti", "Documenti/Fatture", "Desktop").
        string[] parts = raw.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            errorOutcome = FileNavigationOutcome.BlockedInvalidArguments;
            errorMessage = "Percorso non valido.";
            return null;
        }

        string head = parts[0];
        string? remainder = parts.Length > 1 ? Path.Combine(parts.Skip(1).ToArray()) : null;

        // 1) Try well-known Italian/English special folder alias (only accepted if that folder is authorized).
        string? specialTarget = _specialFolderAliasResolver(head);
        if (!string.IsNullOrWhiteSpace(specialTarget))
        {
            string combined = remainder is null ? specialTarget : Path.Combine(specialTarget, remainder);
            string normalizedCombined = NormalizePath(combined);
            if (FindMatchingAuthorizedRoot(normalizedCombined, existingRoots) is not null)
            {
                return normalizedCombined;
            }

            errorOutcome = FileNavigationOutcome.BlockedNotAuthorized;
            errorMessage = $"La cartella '{head}' non è tra le cartelle autorizzate. Aggiungila in Impostazioni → 5. Cartelle autorizzate.";
            return null;
        }

        // 2) Try matching the leaf directory name of an authorized root (e.g. "Progetti" -> "C:\Users\...\Progetti").
        List<string> matchingRoots = existingRoots
            .Where(r => string.Equals(Path.GetFileName(r), head, _pathComparison))
            .ToList();

        if (matchingRoots.Count == 1)
        {
            return remainder is null ? matchingRoots[0] : Path.Combine(matchingRoots[0], remainder);
        }

        if (matchingRoots.Count > 1)
        {
            errorOutcome = FileNavigationOutcome.BlockedInvalidArguments;
            errorMessage = $"Esistono più cartelle autorizzate chiamate '{head}'. Specifica il percorso completo.";
            return null;
        }

        errorOutcome = FileNavigationOutcome.BlockedNotAuthorized;
        errorMessage = "Accesso negato: percorso non riconosciuto tra le cartelle autorizzate.";
        return null;
    }

    private string? FindMatchingAuthorizedRoot(string candidatePath, List<string> normalizedRoots)
    {
        // Prefer the most specific (longest) matching authorized root.
        string? best = null;
        foreach (string root in normalizedRoots)
        {
            if (IsSameOrChildPath(candidatePath, root))
            {
                if (best is null || root.Length > best.Length)
                {
                    best = root;
                }
            }
        }

        return best;
    }

    private bool VerifyExistingAncestorNoReparseEscape(string targetPath, string authorizedRoot)
    {
        try
        {
            string? current = Path.GetDirectoryName(targetPath);
            while (!string.IsNullOrEmpty(current))
            {
                string norm = NormalizePath(current);
                if (!IsSameOrChildPath(norm, authorizedRoot))
                {
                    return false;
                }

                if (Directory.Exists(norm))
                {
                    return VerifyNoReparseEscape(norm, authorizedRoot, isDirectory: true);
                }

                if (string.Equals(norm, authorizedRoot, _pathComparison))
                {
                    return true;
                }

                current = Path.GetDirectoryName(norm);
            }

            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private bool VerifyNoReparseEscape(string targetPath, string authorizedRoot, bool isDirectory)
    {
        try
        {
            string resolvedRoot = ResolveFinalDirectoryPath(authorizedRoot);

            if (isDirectory)
            {
                string resolvedTarget = ResolveFinalDirectoryPath(targetPath);
                if (!IsSameOrChildPath(resolvedTarget, resolvedRoot))
                {
                    return false;
                }
            }
            else
            {
                var fileInfo = new FileInfo(targetPath);
                FileSystemInfo? finalFileTarget = fileInfo.ResolveLinkTarget(returnFinalTarget: true);
                string resolvedFile = NormalizePath(finalFileTarget?.FullName ?? fileInfo.FullName);
                if (!IsSameOrChildPath(resolvedFile, resolvedRoot))
                {
                    return false;
                }

                if (IsSensitivePathOrName(resolvedFile))
                {
                    return false;
                }
            }

            // Walk every directory component from target (or parent dir for files) up to authorizedRoot.
            DirectoryInfo? current = isDirectory
                ? new DirectoryInfo(targetPath)
                : new FileInfo(targetPath).Directory;

            while (current is not null)
            {
                string currentNorm = NormalizePath(current.FullName);
                string resolvedCurrent = ResolveFinalDirectoryPath(currentNorm);
                if (!IsSameOrChildPath(resolvedCurrent, resolvedRoot))
                {
                    return false;
                }

                if (string.Equals(currentNorm, authorizedRoot, _pathComparison))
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
        return NormalizePath(target?.FullName ?? info.FullName);
    }

    private bool IsSameOrChildPath(string candidate, string root)
    {
        if (string.Equals(candidate, root, _pathComparison))
        {
            return true;
        }

        string rootWithSep = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return candidate.StartsWith(rootWithSep, _pathComparison);
    }

    private static string NormalizePath(string path)
    {
        string full = Path.GetFullPath(path);
        string root = Path.GetPathRoot(full) ?? string.Empty;
        return full.Length > root.Length
            ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : full;
    }

    private static string? ResolveDefaultSpecialFolderAlias(string alias)
    {
        if (FriendlyAliases.TryGetValue(alias, out Environment.SpecialFolder folder))
        {
            string path = Environment.GetFolderPath(folder);
            return string.IsNullOrWhiteSpace(path) ? null : path;
        }

        if (string.Equals(alias, "download", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(alias, "downloads", StringComparison.OrdinalIgnoreCase))
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(profile))
            {
                return Path.Combine(profile, "Downloads");
            }
        }

        return null;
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

    private static FilePathValidationResult Fail(FileNavigationOutcome outcome, string error) =>
        new(
            IsValid: false,
            FailureOutcome: outcome,
            ErrorMessage: error,
            CanonicalPath: null,
            MatchedAuthorizedRoot: null,
            ExistsAsDirectory: false,
            ExistsAsFile: false);

    [GeneratedRegex(@"(?:AIza[0-9A-Za-z_-]{20,}|gsk_[A-Za-z0-9_\-]{16,}|github_pat_[A-Za-z0-9_]{10,}|gh[pousr]_[A-Za-z0-9]{16,}|grail_al_[A-Za-z0-9_\-]{12,})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitivePathTokenRegex();
}
