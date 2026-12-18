using System.Text.RegularExpressions;
using Grail.Core.Policy;

namespace Grail.Core.FileNavigation;

/// <summary>
/// Read-only file navigation service confined strictly to user-authorized folders,
/// with traversal/symlink-escape guards, secret path filtering/redaction, bounded results,
/// kill switch enforcement, and metadata-only audit logging.
/// Never reads file contents and never writes, moves, or deletes files.
/// </summary>
public sealed class FileNavigationService(
    FileNavigationConfigStore configStore,
    KillSwitch killSwitch,
    IExplorerLauncher? explorerLauncher = null,
    IFileNavigationAuditSink? auditSink = null,
    SharedKillSwitchState? sharedKillSwitch = null,
    FileNavigationPathGuard? pathGuard = null,
    Func<string?>? activeSecretProvider = null)
{
    private readonly FileNavigationConfigStore _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
    private readonly KillSwitch _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
    private readonly IExplorerLauncher? _explorerLauncher = explorerLauncher;
    private readonly IFileNavigationAuditSink? _auditSink = auditSink;
    private readonly SharedKillSwitchState? _sharedKillSwitch = sharedKillSwitch;
    private readonly FileNavigationPathGuard _guard = pathGuard ?? new FileNavigationPathGuard();
    private readonly Func<string?>? _activeSecretProvider = activeSecretProvider;

    public FileNavigationSettings GetSettings() => _configStore.Load();

    public FileNavigationSettings SaveSettings(FileNavigationSettings settings) => _configStore.Save(settings);

    public FileNavigationSettings AddAllowedFolder(string folderPath) => _configStore.AddFolder(folderPath);

    public FileNavigationSettings RemoveAllowedFolder(string folderPath) => _configStore.RemoveFolder(folderPath);

    public FileNavigationSettings SetAllowAllFolders(bool allowAllFolders) => _configStore.SetAllowAllFolders(allowAllFolders);

    public DirectoryListingResult ListDirectory(string? path, int? maxEntries = null)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("list_directory", FileNavigationOutcome.BlockedKillSwitch, 0, false, true, "BlockedKillSwitch");
            return new DirectoryListingResult(
                false, FileNavigationOutcome.BlockedKillSwitch, path, null, [], 0, false, null, 0, 0,
                "Operazione bloccata dallo Stop emergenza.");
        }

        FileNavigationSettings settings = _configStore.Load();
        int limit = Math.Clamp(maxEntries ?? FileNavigationDefaults.DefaultMaxEntries, 1, FileNavigationDefaults.HardMaxEntries);
        string? activeSecret = SafeGetActiveSecret();

        // If no path is specified, return the list of authorized root folders so the model knows what is accessible.
        if (string.IsNullOrWhiteSpace(path))
        {
            List<string> roots = _guard.GetExistingNormalizedRoots(settings);
            if (roots.Count == 0)
            {
                Audit("list_directory", FileNavigationOutcome.BlockedNotAuthorized, 0, false, true, "NoAuthorizedFolders");
                return new DirectoryListingResult(
                    false, FileNavigationOutcome.BlockedNotAuthorized, null, null, [], 0, false, null, 0, 0,
                    "Nessuna cartella autorizzata configurata. Aggiungi almeno una cartella (o attiva 'Tutte') in Impostazioni → Cartelle autorizzate.");
            }

            var rootEntries = new List<FileSystemEntryInfo>();
            bool truncatedRoots = false;
            foreach (string root in roots)
            {
                if (rootEntries.Count >= limit)
                {
                    truncatedRoots = true;
                    break;
                }

                var info = new DirectoryInfo(root);
                rootEntries.Add(BuildDirectoryEntry(info, root, activeSecret));
            }

            Audit("list_directory", FileNavigationOutcome.Succeeded, rootEntries.Count, truncatedRoots, true, "ListedAuthorizedRoots");
            return new DirectoryListingResult(
                true,
                FileNavigationOutcome.Succeeded,
                null,
                settings.AllowAllFolders ? "Tutte le cartelle locali (esclusi percorsi sensibili)" : "Cartelle autorizzate",
                rootEntries,
                rootEntries.Count,
                truncatedRoots,
                truncatedRoots ? $"Risultati limitati a {limit} voci." : null,
                0,
                0);
        }

        FilePathValidationResult validation = _guard.ValidatePath(settings, path, requireExisting: true);
        if (!validation.IsValid)
        {
            Audit("list_directory", validation.FailureOutcome, 0, false, true, validation.FailureOutcome.ToString());
            return new DirectoryListingResult(
                false, validation.FailureOutcome, null, null, [], 0, false, null, 0, 0,
                validation.ErrorMessage);
        }

        if (!validation.ExistsAsDirectory)
        {
            Audit("list_directory", FileNavigationOutcome.BlockedInvalidArguments, 0, false, false, "TargetIsFileNotDirectory");
            return new DirectoryListingResult(
                false, FileNavigationOutcome.BlockedInvalidArguments, null,
                FileNavigationPathGuard.RedactDisplayPath(validation.CanonicalPath!, activeSecret),
                [], 0, false, null, 0, 0,
                "Il percorso indicato è un file, non una cartella. Usa get_file_info per i dettagli del file.");
        }

        string canonicalDir = validation.CanonicalPath!;
        string authorizedRoot = validation.MatchedAuthorizedRoot!;

        var entries = new List<FileSystemEntryInfo>();
        int hiddenSensitive = 0;
        int skippedLinks = 0;
        bool truncated = false;

        try
        {
            var dirInfo = new DirectoryInfo(canonicalDir);
            IEnumerable<FileSystemInfo> children = dirInfo
                .EnumerateFileSystemInfos()
                .OrderByDescending(static e => e is DirectoryInfo)
                .ThenBy(static e => e.Name, StringComparer.OrdinalIgnoreCase);

            foreach (FileSystemInfo child in children)
            {
                if (IsKillSwitchEngaged())
                {
                    Audit("list_directory", FileNavigationOutcome.BlockedKillSwitch, entries.Count, true, true, "KillSwitchDuringList");
                    return new DirectoryListingResult(
                        false, FileNavigationOutcome.BlockedKillSwitch, null, null, [], 0, false, null, hiddenSensitive, skippedLinks,
                        "Operazione interrotta dallo Stop emergenza.");
                }

                bool childIsDir = child is DirectoryInfo;
                if (FileNavigationPathGuard.IsSensitivePathOrName(child.FullName))
                {
                    hiddenSensitive++;
                    continue;
                }

                if (!_guard.IsEntrySafeWithinRoot(child.FullName, authorizedRoot, childIsDir))
                {
                    skippedLinks++;
                    continue;
                }

                if (entries.Count >= limit)
                {
                    truncated = true;
                    break;
                }

                entries.Add(childIsDir
                    ? BuildDirectoryEntry((DirectoryInfo)child, authorizedRoot, activeSecret)
                    : BuildFileEntry((FileInfo)child, authorizedRoot, activeSecret));
            }
        }
        catch (UnauthorizedAccessException)
        {
            Audit("list_directory", FileNavigationOutcome.Error, 0, false, true, "UnauthorizedAccess");
            return new DirectoryListingResult(
                false, FileNavigationOutcome.Error, null,
                FileNavigationPathGuard.RedactDisplayPath(canonicalDir, activeSecret),
                [], 0, false, null, hiddenSensitive, skippedLinks,
                "Accesso negato dal sistema operativo alla cartella richiesta.");
        }
        catch (IOException)
        {
            Audit("list_directory", FileNavigationOutcome.Error, 0, false, true, "IoError");
            return new DirectoryListingResult(
                false, FileNavigationOutcome.Error, null,
                FileNavigationPathGuard.RedactDisplayPath(canonicalDir, activeSecret),
                [], 0, false, null, hiddenSensitive, skippedLinks,
                "Errore di lettura durante l'elenco della cartella.");
        }

        Audit("list_directory", FileNavigationOutcome.Succeeded, entries.Count, truncated, true,
            truncated ? "Truncated" : "OK");

        return new DirectoryListingResult(
            true,
            FileNavigationOutcome.Succeeded,
            FileNavigationPathGuard.RedactDisplayPath(path, activeSecret),
            FileNavigationPathGuard.RedactDisplayPath(canonicalDir, activeSecret),
            entries,
            entries.Count,
            truncated,
            truncated ? $"Elenco limitato alle prime {limit} voci." : null,
            hiddenSensitive,
            skippedLinks);
    }

    public FileSearchResult SearchFiles(
        string query,
        string? path = null,
        int? maxEntries = null,
        int? maxDepth = null)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("search_files", FileNavigationOutcome.BlockedKillSwitch, 0, false, true, "BlockedKillSwitch");
            return new FileSearchResult(
                false, FileNavigationOutcome.BlockedKillSwitch, string.Empty, null, [], 0, false, null, 0, 0,
                "Operazione bloccata dallo Stop emergenza.");
        }

        string cleanQuery = (query ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanQuery) ||
            cleanQuery.Length > FileNavigationDefaults.MaxQueryLength ||
            cleanQuery.Any(char.IsControl))
        {
            Audit("search_files", FileNavigationOutcome.BlockedInvalidArguments, 0, false, true, "InvalidQuery");
            return new FileSearchResult(
                false, FileNavigationOutcome.BlockedInvalidArguments, string.Empty, null, [], 0, false, null, 0, 0,
                "Specifica un nome file o un pattern di ricerca valido (es. 'fattura' o '*.pdf').");
        }

        FileNavigationSettings settings = _configStore.Load();
        int limit = Math.Clamp(maxEntries ?? FileNavigationDefaults.DefaultMaxEntries, 1, FileNavigationDefaults.HardMaxEntries);
        int depthLimit = Math.Clamp(maxDepth ?? FileNavigationDefaults.DefaultMaxSearchDepth, 0, FileNavigationDefaults.HardMaxSearchDepth);
        string? activeSecret = SafeGetActiveSecret();

        var searchRoots = new List<(string StartDir, string AuthorizedRoot)>();
        string scopeDisplay;

        if (!string.IsNullOrWhiteSpace(path))
        {
            FilePathValidationResult validation = _guard.ValidatePath(settings, path, requireExisting: true);
            if (!validation.IsValid)
            {
                Audit("search_files", validation.FailureOutcome, 0, false, true, validation.FailureOutcome.ToString());
                return new FileSearchResult(
                    false, validation.FailureOutcome, FileNavigationPathGuard.RedactDisplayPath(cleanQuery, activeSecret), null,
                    [], 0, false, null, 0, 0, validation.ErrorMessage);
            }

            if (!validation.ExistsAsDirectory)
            {
                Audit("search_files", FileNavigationOutcome.BlockedInvalidArguments, 0, false, false, "SearchScopeNotDirectory");
                return new FileSearchResult(
                    false, FileNavigationOutcome.BlockedInvalidArguments, FileNavigationPathGuard.RedactDisplayPath(cleanQuery, activeSecret), null,
                    [], 0, false, null, 0, 0, "Il percorso di ricerca deve essere una cartella autorizzata.");
            }

            searchRoots.Add((validation.CanonicalPath!, validation.MatchedAuthorizedRoot!));
            scopeDisplay = FileNavigationPathGuard.RedactDisplayPath(validation.CanonicalPath!, activeSecret);
        }
        else
        {
            List<string> roots = _guard.GetExistingNormalizedRoots(settings);
            if (roots.Count == 0)
            {
                Audit("search_files", FileNavigationOutcome.BlockedNotAuthorized, 0, false, true, "NoAuthorizedFolders");
                return new FileSearchResult(
                    false, FileNavigationOutcome.BlockedNotAuthorized, FileNavigationPathGuard.RedactDisplayPath(cleanQuery, activeSecret), null,
                    [], 0, false, null, 0, 0,
                    "Nessuna cartella autorizzata configurata. Aggiungi almeno una cartella (o attiva 'Tutte') in Impostazioni → Cartelle autorizzate.");
            }

            foreach (string root in roots)
            {
                searchRoots.Add((root, root));
            }

            scopeDisplay = "Tutte le cartelle autorizzate";
        }

        Func<string, bool> matcher = BuildNameMatcher(cleanQuery);
        var matches = new List<FileSystemEntryInfo>();
        int hiddenSensitive = 0;
        int skippedLinks = 0;
        int visited = 0;
        bool truncated = false;
        string? truncationReason = null;

        foreach ((string startDir, string authorizedRoot) in searchRoots)
        {
            var queue = new Queue<(string Dir, int Depth)>();
            queue.Enqueue((startDir, 0));

            while (queue.Count > 0 && !truncated)
            {
                if (IsKillSwitchEngaged())
                {
                    Audit("search_files", FileNavigationOutcome.BlockedKillSwitch, matches.Count, true, true, "KillSwitchDuringSearch");
                    return new FileSearchResult(
                        false, FileNavigationOutcome.BlockedKillSwitch, FileNavigationPathGuard.RedactDisplayPath(cleanQuery, activeSecret),
                        scopeDisplay, [], 0, false, null, hiddenSensitive, skippedLinks,
                        "Ricerca interrotta dallo Stop emergenza.");
                }

                (string currentDir, int depth) = queue.Dequeue();
                IEnumerable<FileSystemInfo> children;
                try
                {
                    children = new DirectoryInfo(currentDir).EnumerateFileSystemInfos();
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                {
                    continue;
                }

                foreach (FileSystemInfo child in children)
                {
                    visited++;
                    if (visited > FileNavigationDefaults.MaxVisitedEntriesPerSearch)
                    {
                        truncated = true;
                        truncationReason = $"Ricerca interrotta al limite di sicurezza di {FileNavigationDefaults.MaxVisitedEntriesPerSearch} elementi scansionati.";
                        break;
                    }

                    bool childIsDir = child is DirectoryInfo;
                    if (FileNavigationPathGuard.IsSensitivePathOrName(child.FullName))
                    {
                        hiddenSensitive++;
                        continue;
                    }

                    if (!_guard.IsEntrySafeWithinRoot(child.FullName, authorizedRoot, childIsDir))
                    {
                        skippedLinks++;
                        continue;
                    }

                    if (matcher(child.Name))
                    {
                        if (matches.Count >= limit)
                        {
                            truncated = true;
                            truncationReason = $"Risultati limitati ai primi {limit} elementi trovati.";
                            break;
                        }

                        matches.Add(childIsDir
                            ? BuildDirectoryEntry((DirectoryInfo)child, authorizedRoot, activeSecret)
                            : BuildFileEntry((FileInfo)child, authorizedRoot, activeSecret));
                    }

                    // Do not descend into directory reparse points/symlinks to prevent cycles or escapes.
                    if (childIsDir &&
                        depth < depthLimit &&
                        (child.Attributes & FileAttributes.ReparsePoint) == 0)
                    {
                        queue.Enqueue((child.FullName, depth + 1));
                    }
                }
            }
        }

        Audit("search_files", FileNavigationOutcome.Succeeded, matches.Count, truncated, true,
            truncated ? "Truncated" : "OK");

        return new FileSearchResult(
            true,
            FileNavigationOutcome.Succeeded,
            FileNavigationPathGuard.RedactDisplayPath(cleanQuery, activeSecret),
            scopeDisplay,
            matches,
            matches.Count,
            truncated,
            truncationReason,
            hiddenSensitive,
            skippedLinks);
    }

    public FileInfoResult GetFileInfo(string path)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("get_file_info", FileNavigationOutcome.BlockedKillSwitch, 0, false, false, "BlockedKillSwitch");
            return new FileInfoResult(
                false, FileNavigationOutcome.BlockedKillSwitch, null, null,
                "Operazione bloccata dallo Stop emergenza.");
        }

        FileNavigationSettings settings = _configStore.Load();
        FilePathValidationResult validation = _guard.ValidatePath(settings, path, requireExisting: true);
        if (!validation.IsValid)
        {
            Audit("get_file_info", validation.FailureOutcome, 0, false, false, validation.FailureOutcome.ToString());
            return new FileInfoResult(false, validation.FailureOutcome, null, null, validation.ErrorMessage);
        }

        string? activeSecret = SafeGetActiveSecret();
        string canonical = validation.CanonicalPath!;
        string root = validation.MatchedAuthorizedRoot!;

        try
        {
            if (validation.ExistsAsDirectory)
            {
                var dir = new DirectoryInfo(canonical);
                FileSystemEntryInfo entry = BuildDirectoryEntry(dir, root, activeSecret);
                Audit("get_file_info", FileNavigationOutcome.Succeeded, 1, false, true, "OK");
                return new FileInfoResult(true, FileNavigationOutcome.Succeeded, entry, dir.CreationTimeUtc);
            }
            else
            {
                var file = new FileInfo(canonical);
                FileSystemEntryInfo entry = BuildFileEntry(file, root, activeSecret);
                Audit("get_file_info", FileNavigationOutcome.Succeeded, 1, false, false, "OK");
                return new FileInfoResult(true, FileNavigationOutcome.Succeeded, entry, file.CreationTimeUtc);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            Audit("get_file_info", FileNavigationOutcome.Error, 0, false, validation.ExistsAsDirectory, "IoOrAccessError");
            return new FileInfoResult(
                false, FileNavigationOutcome.Error, null, null,
                "Impossibile leggere i metadati dell'elemento richiesto.");
        }
    }

    public ExplorerOpenResult OpenInExplorer(string path)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("open_in_explorer", FileNavigationOutcome.BlockedKillSwitch, 0, false, false, "BlockedKillSwitch");
            return new ExplorerOpenResult(
                false, FileNavigationOutcome.BlockedKillSwitch, null, null, null,
                "Operazione bloccata dallo Stop emergenza.");
        }

        if (_explorerLauncher is null)
        {
            Audit("open_in_explorer", FileNavigationOutcome.Error, 0, false, false, "LauncherUnavailable");
            return new ExplorerOpenResult(
                false, FileNavigationOutcome.Error, null, null, null,
                "Apertura in Esplora file non disponibile in questo ambiente.");
        }

        FileNavigationSettings settings = _configStore.Load();
        FilePathValidationResult validation = _guard.ValidatePath(settings, path, requireExisting: true);
        if (!validation.IsValid)
        {
            Audit("open_in_explorer", validation.FailureOutcome, 0, false, false, validation.FailureOutcome.ToString());
            return new ExplorerOpenResult(false, validation.FailureOutcome, null, null, null, validation.ErrorMessage);
        }

        string? activeSecret = SafeGetActiveSecret();
        string canonical = validation.CanonicalPath!;
        string display = FileNavigationPathGuard.RedactDisplayPath(canonical, activeSecret);

        try
        {
            int? pid = validation.ExistsAsDirectory
                ? _explorerLauncher.OpenFolder(canonical)
                : _explorerLauncher.SelectFile(canonical);

            Audit("open_in_explorer", FileNavigationOutcome.Succeeded, 1, false, validation.ExistsAsDirectory, "OK");
            return new ExplorerOpenResult(
                true,
                FileNavigationOutcome.Succeeded,
                validation.ExistsAsDirectory ? "directory" : "file",
                display,
                pid);
        }
        catch (Exception)
        {
            Audit("open_in_explorer", FileNavigationOutcome.Error, 0, false, validation.ExistsAsDirectory, "ExplorerLaunchFailed");
            return new ExplorerOpenResult(
                false, FileNavigationOutcome.Error,
                validation.ExistsAsDirectory ? "directory" : "file",
                display,
                null,
                "Impossibile aprire il percorso in Esplora file.");
        }
    }

    private bool IsKillSwitchEngaged() =>
        _killSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() ?? false);

    private string? SafeGetActiveSecret()
    {
        try
        {
            return _activeSecretProvider?.Invoke();
        }
        catch
        {
            return null;
        }
    }

    private void Audit(
        string operation,
        FileNavigationOutcome outcome,
        int entryCount,
        bool wasTruncated,
        bool isDirectory,
        string summary)
    {
        _auditSink?.AppendFileNavigationAuditEntry(operation, outcome, entryCount, wasTruncated, isDirectory, summary);
    }

    private static FileSystemEntryInfo BuildDirectoryEntry(DirectoryInfo dir, string authorizedRoot, string? activeSecret)
    {
        string rel = Path.GetRelativePath(authorizedRoot, dir.FullName);
        return new FileSystemEntryInfo(
            Name: FileNavigationPathGuard.RedactDisplayPath(dir.Name, activeSecret),
            RelativePath: FileNavigationPathGuard.RedactDisplayPath(rel, activeSecret),
            DisplayPath: FileNavigationPathGuard.RedactDisplayPath(dir.FullName, activeSecret),
            Kind: "directory",
            SizeBytes: null,
            LastModifiedUtc: dir.LastWriteTimeUtc,
            Extension: null,
            IsReadOnly: (dir.Attributes & FileAttributes.ReadOnly) != 0,
            IsHidden: (dir.Attributes & FileAttributes.Hidden) != 0);
    }

    private static FileSystemEntryInfo BuildFileEntry(FileInfo file, string authorizedRoot, string? activeSecret)
    {
        string rel = Path.GetRelativePath(authorizedRoot, file.FullName);
        return new FileSystemEntryInfo(
            Name: FileNavigationPathGuard.RedactDisplayPath(file.Name, activeSecret),
            RelativePath: FileNavigationPathGuard.RedactDisplayPath(rel, activeSecret),
            DisplayPath: FileNavigationPathGuard.RedactDisplayPath(file.FullName, activeSecret),
            Kind: "file",
            SizeBytes: file.Length,
            LastModifiedUtc: file.LastWriteTimeUtc,
            Extension: string.IsNullOrEmpty(file.Extension) ? null : file.Extension.ToLowerInvariant(),
            IsReadOnly: file.IsReadOnly,
            IsHidden: (file.Attributes & FileAttributes.Hidden) != 0);
    }

    private static Func<string, bool> BuildNameMatcher(string query)
    {
        if (query.Contains('*') || query.Contains('?'))
        {
            string pattern = "^" + Regex.Escape(query).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            var regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return name => regex.IsMatch(name);
        }

        return name => name.Contains(query, StringComparison.OrdinalIgnoreCase);
    }
}

