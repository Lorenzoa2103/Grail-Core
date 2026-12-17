using System.Text;
using Grail.Core.FileNavigation;
using Grail.Core.Policy;
using Grail.Core.Security;

namespace Grail.Core.Files;

public static class FileOperationsDefaults
{
    public const int DefaultReadMaxChars = 16_000;
    public const int HardReadMaxChars = 64_000;
    public const long MaxReadFileBytes = 2 * 1024 * 1024;
    public const int MaxWriteContentChars = 512 * 1024;
    public const long MaxCopyFileBytes = 20 * 1024 * 1024;
    public const int BinaryProbeBytes = 4096;
}

public sealed record ReadFileResult(
    bool IsSuccess,
    FileNavigationOutcome Outcome,
    string? DisplayPath,
    string? Content,
    int ReturnedChars,
    int TotalChars,
    int OffsetChars,
    long FileSizeBytes,
    bool WasTruncated,
    string? ErrorMessage = null);

public sealed record FileMutationResult(
    bool IsSuccess,
    FileNavigationOutcome Outcome,
    string Operation,
    string? SourceDisplayPath,
    string? DestinationDisplayPath,
    long? BytesAffected,
    string? QuarantineId,
    string Message);

/// <summary>
/// Bounded, allowlist-confined file operations (read text, write, rename, move, copy, quarantine delete/restore/purge).
/// Reuses <see cref="FileNavigationPathGuard"/> (traversal, UNC, symlink/reparse escape, sensitive paths),
/// <see cref="ToolOutputSanitizer"/> for secret redaction, <see cref="FileQuarantineStore"/> for safe deletion,
/// kill switch enforcement, and metadata-only audit logging.
/// </summary>
public sealed class FileOperationsService(
    FileNavigationConfigStore configStore,
    FileQuarantineStore quarantineStore,
    KillSwitch killSwitch,
    IFileNavigationAuditSink? auditSink = null,
    SharedKillSwitchState? sharedKillSwitch = null,
    FileNavigationPathGuard? pathGuard = null,
    Func<string?>? activeSecretProvider = null,
    Func<string, bool>? canWriteFolder = null)
{
    private readonly FileNavigationConfigStore _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
    private readonly FileQuarantineStore _quarantine = quarantineStore ?? throw new ArgumentNullException(nameof(quarantineStore));
    private readonly KillSwitch _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
    private readonly IFileNavigationAuditSink? _auditSink = auditSink;
    private readonly SharedKillSwitchState? _sharedKillSwitch = sharedKillSwitch;
    private readonly FileNavigationPathGuard _guard = pathGuard ?? new FileNavigationPathGuard();
    private readonly Func<string?>? _activeSecretProvider = activeSecretProvider;
    private readonly Func<string, bool>? _canWriteFolder = canWriteFolder;

    public FileQuarantineStore QuarantineStore => _quarantine;

    public string? TryResolveAuthorizedFilePath(string? requestedPath, bool requireExisting = false)
    {
        if (string.IsNullOrWhiteSpace(requestedPath))
        {
            return null;
        }

        FileNavigationSettings settings = _configStore.Load();
        FilePathValidationResult check = _guard.ValidatePath(settings.AllowedFolders, requestedPath, requireExisting);
        return check.IsValid ? check.CanonicalPath : null;
    }

    public ReadFileResult ReadTextFile(string? path, int? maxChars = null, int offsetChars = 0)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("read_file", FileNavigationOutcome.BlockedKillSwitch, 0, false, false, "BlockedKillSwitch");
            return FailRead(FileNavigationOutcome.BlockedKillSwitch, "Operazione bloccata dallo Stop emergenza.");
        }

        if (offsetChars < 0)
        {
            return FailRead(FileNavigationOutcome.BlockedInvalidArguments, "offset_chars non può essere negativo.");
        }

        int limit = Math.Clamp(maxChars ?? FileOperationsDefaults.DefaultReadMaxChars, 1, FileOperationsDefaults.HardReadMaxChars);
        FileNavigationSettings settings = _configStore.Load();
        FilePathValidationResult validation = _guard.ValidatePath(settings.AllowedFolders, path, requireExisting: true);
        if (!validation.IsValid)
        {
            Audit("read_file", validation.FailureOutcome, 0, false, false, validation.FailureOutcome.ToString());
            return FailRead(validation.FailureOutcome, validation.ErrorMessage ?? "Percorso non valido.");
        }

        if (!validation.ExistsAsFile || string.IsNullOrEmpty(validation.CanonicalPath))
        {
            Audit("read_file", FileNavigationOutcome.BlockedInvalidArguments, 0, false, true, "TargetIsDirectory");
            return FailRead(FileNavigationOutcome.BlockedInvalidArguments, "Il percorso indicato è una cartella, non un file.");
        }

        string canonical = validation.CanonicalPath;
        string? activeSecret = SafeGetActiveSecret();
        string display = FileNavigationPathGuard.RedactDisplayPath(canonical, activeSecret);

        try
        {
            var info = new FileInfo(canonical);
            if (info.Length > FileOperationsDefaults.MaxReadFileBytes)
            {
                Audit("read_file", FileNavigationOutcome.BlockedInvalidArguments, 0, true, false, "FileTooLarge");
                return FailRead(FileNavigationOutcome.BlockedInvalidArguments,
                    $"Il file supera il limite di lettura ({FileOperationsDefaults.MaxReadFileBytes / (1024 * 1024)} MB).");
            }

            byte[] bytes = File.ReadAllBytes(canonical);
            if (LooksBinary(bytes))
            {
                Audit("read_file", FileNavigationOutcome.BlockedInvalidArguments, 0, false, false, "BinaryFileRejected");
                return FailRead(FileNavigationOutcome.BlockedInvalidArguments, "Il file sembra binario e non può essere letto come testo.");
            }

            string rawText = DecodeUtf8(bytes);
            int totalChars = rawText.Length;
            string slice = offsetChars >= totalChars
                ? string.Empty
                : rawText.Substring(offsetChars, Math.Min(limit, totalChars - offsetChars));

            SanitizedToolOutput sanitized = ToolOutputSanitizer.Sanitize(slice, activeSecret, limit);
            bool truncated = offsetChars + slice.Length < totalChars || sanitized.WasTruncated;

            Audit("read_file", FileNavigationOutcome.Succeeded, 1, truncated, false, "OK");
            return new ReadFileResult(
                true,
                FileNavigationOutcome.Succeeded,
                display,
                sanitized.Text,
                sanitized.Text.Length,
                totalChars,
                offsetChars,
                info.Length,
                truncated);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Audit("read_file", FileNavigationOutcome.Error, 0, false, false, ex.GetType().Name);
            return FailRead(FileNavigationOutcome.Error, $"Impossibile leggere il file: {ex.GetType().Name}.");
        }
    }

    public FileMutationResult WriteTextFile(string? path, string content, bool overwrite = true, bool createParentDirs = false)
    {
        if (IsKillSwitchEngaged())
        {
            return BlockedMutation("write_file", FileNavigationOutcome.BlockedKillSwitch, "Operazione bloccata dallo Stop emergenza.");
        }

        content ??= string.Empty;
        if (content.Length > FileOperationsDefaults.MaxWriteContentChars)
        {
            return BlockedMutation("write_file", FileNavigationOutcome.BlockedInvalidArguments,
                $"Contenuto troppo grande (massimo {FileOperationsDefaults.MaxWriteContentChars} caratteri).");
        }

        FileNavigationSettings settings = _configStore.Load();
        FilePathValidationResult validation = _guard.ValidatePath(settings.AllowedFolders, path, requireExisting: false);
        if (!validation.IsValid || string.IsNullOrEmpty(validation.CanonicalPath))
        {
            return BlockedMutation("write_file", validation.FailureOutcome, validation.ErrorMessage ?? "Percorso non valido.");
        }

        if (validation.ExistsAsDirectory)
        {
            return BlockedMutation("write_file", FileNavigationOutcome.BlockedInvalidArguments, "Il percorso indicato è una cartella esistente.");
        }

        if (validation.ExistsAsFile && !overwrite)
        {
            return BlockedMutation("write_file", FileNavigationOutcome.BlockedInvalidArguments, "Il file esiste già e overwrite è impostato su false.");
        }

        if (_canWriteFolder is not null && !_canWriteFolder(validation.CanonicalPath))
        {
            return BlockedMutation("write_file", FileNavigationOutcome.BlockedNotAuthorized, "La cartella è impostata in sola lettura. Cambia la regola in Impostazioni → 13. Autonomia sicura.");
        }

        string canonical = validation.CanonicalPath;
        string? parentDir = Path.GetDirectoryName(canonical);
        if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
        {
            if (!createParentDirs)
            {
                return BlockedMutation("write_file", FileNavigationOutcome.NotFound, "La cartella padre non esiste. Imposta create_parent_dirs=true per crearla.");
            }

            Directory.CreateDirectory(parentDir);
        }

        try
        {
            byte[] encoded = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
            string tmp = canonical + ".grail.tmp." + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllBytes(tmp, encoded);
            File.Move(tmp, canonical, overwrite: true);

            string display = FileNavigationPathGuard.RedactDisplayPath(canonical, SafeGetActiveSecret());
            Audit("write_file", FileNavigationOutcome.Succeeded, 1, false, false, validation.ExistsAsFile ? "Overwritten" : "Created");
            return new FileMutationResult(true, FileNavigationOutcome.Succeeded, "write_file", null, display, encoded.LongLength, null,
                validation.ExistsAsFile ? "File aggiornato correttamente." : "File creato correttamente.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Audit("write_file", FileNavigationOutcome.Error, 0, false, false, ex.GetType().Name);
            return new FileMutationResult(false, FileNavigationOutcome.Error, "write_file", null, null, null, null, $"Errore scrittura file: {ex.GetType().Name}.");
        }
    }

    public FileMutationResult RenameFile(string? path, string? newName, bool overwrite = false)
    {
        if (IsKillSwitchEngaged())
        {
            return BlockedMutation("rename_file", FileNavigationOutcome.BlockedKillSwitch, "Operazione bloccata dallo Stop emergenza.");
        }

        string cleanName = (newName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanName) ||
            cleanName.Length > 200 ||
            cleanName.Contains('/') ||
            cleanName.Contains('\\') ||
            cleanName.Contains("..") ||
            cleanName.Any(char.IsControl))
        {
            return BlockedMutation("rename_file", FileNavigationOutcome.BlockedInvalidArguments, "Nuovo nome file non valido.");
        }

        FileNavigationSettings settings = _configStore.Load();
        FilePathValidationResult src = _guard.ValidatePath(settings.AllowedFolders, path, requireExisting: true);
        if (!src.IsValid || string.IsNullOrEmpty(src.CanonicalPath))
        {
            return BlockedMutation("rename_file", src.FailureOutcome, src.ErrorMessage ?? "Percorso sorgente non valido.");
        }

        string? parentDir = Path.GetDirectoryName(src.CanonicalPath);
        if (string.IsNullOrEmpty(parentDir))
        {
            return BlockedMutation("rename_file", FileNavigationOutcome.BlockedInvalidArguments, "Impossibile rinominare la radice.");
        }

        string destCandidate = Path.Combine(parentDir, cleanName);
        return MoveFileInternal("rename_file", src, destCandidate, settings, overwrite);
    }

    public FileMutationResult MoveFile(string? sourcePath, string? destinationPath, bool overwrite = false)
    {
        if (IsKillSwitchEngaged())
        {
            return BlockedMutation("move_file", FileNavigationOutcome.BlockedKillSwitch, "Operazione bloccata dallo Stop emergenza.");
        }

        FileNavigationSettings settings = _configStore.Load();
        FilePathValidationResult src = _guard.ValidatePath(settings.AllowedFolders, sourcePath, requireExisting: true);
        if (!src.IsValid || string.IsNullOrEmpty(src.CanonicalPath))
        {
            return BlockedMutation("move_file", src.FailureOutcome, src.ErrorMessage ?? "Percorso sorgente non valido.");
        }

        return MoveFileInternal("move_file", src, destinationPath, settings, overwrite);
    }

    public FileMutationResult CopyFile(string? sourcePath, string? destinationPath, bool overwrite = false)
    {
        if (IsKillSwitchEngaged())
        {
            return BlockedMutation("copy_file", FileNavigationOutcome.BlockedKillSwitch, "Operazione bloccata dallo Stop emergenza.");
        }

        FileNavigationSettings settings = _configStore.Load();
        FilePathValidationResult src = _guard.ValidatePath(settings.AllowedFolders, sourcePath, requireExisting: true);
        if (!src.IsValid || string.IsNullOrEmpty(src.CanonicalPath))
        {
            return BlockedMutation("copy_file", src.FailureOutcome, src.ErrorMessage ?? "Percorso sorgente non valido.");
        }

        if (!src.ExistsAsFile)
        {
            return BlockedMutation("copy_file", FileNavigationOutcome.BlockedInvalidArguments, "La copia supporta solo singoli file.");
        }

        FilePathValidationResult dst = _guard.ValidatePath(settings.AllowedFolders, destinationPath, requireExisting: false);
        if (!dst.IsValid || string.IsNullOrEmpty(dst.CanonicalPath))
        {
            return BlockedMutation("copy_file", dst.FailureOutcome, dst.ErrorMessage ?? "Percorso destinazione non valido.");
        }

        if (dst.ExistsAsDirectory)
        {
            return BlockedMutation("copy_file", FileNavigationOutcome.BlockedInvalidArguments, "La destinazione è una cartella esistente; specifica il nome del file.");
        }

        if (dst.ExistsAsFile && !overwrite)
        {
            return BlockedMutation("copy_file", FileNavigationOutcome.BlockedInvalidArguments, "Il file di destinazione esiste già. Imposta overwrite=true per sostituirlo.");
        }

        if (_canWriteFolder is not null && !_canWriteFolder(dst.CanonicalPath))
        {
            return BlockedMutation("copy_file", FileNavigationOutcome.BlockedNotAuthorized, "La cartella di destinazione è impostata in sola lettura.");
        }

        try
        {
            var info = new FileInfo(src.CanonicalPath);
            if (info.Length > FileOperationsDefaults.MaxCopyFileBytes)
            {
                return BlockedMutation("copy_file", FileNavigationOutcome.BlockedInvalidArguments,
                    $"Il file supera il limite di copia ({FileOperationsDefaults.MaxCopyFileBytes / (1024 * 1024)} MB).");
            }

            File.Copy(src.CanonicalPath, dst.CanonicalPath, overwrite);
            string? secret = SafeGetActiveSecret();
            Audit("copy_file", FileNavigationOutcome.Succeeded, 1, false, false, "OK");
            return new FileMutationResult(
                true,
                FileNavigationOutcome.Succeeded,
                "copy_file",
                FileNavigationPathGuard.RedactDisplayPath(src.CanonicalPath, secret),
                FileNavigationPathGuard.RedactDisplayPath(dst.CanonicalPath, secret),
                info.Length,
                null,
                "File copiato correttamente.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Audit("copy_file", FileNavigationOutcome.Error, 0, false, false, ex.GetType().Name);
            return new FileMutationResult(false, FileNavigationOutcome.Error, "copy_file", null, null, null, null, $"Errore copia file: {ex.GetType().Name}.");
        }
    }

    public FileMutationResult DeleteFileToQuarantine(string? path, string? reason = null)
    {
        if (IsKillSwitchEngaged())
        {
            return BlockedMutation("delete_file", FileNavigationOutcome.BlockedKillSwitch, "Operazione bloccata dallo Stop emergenza.");
        }

        FileNavigationSettings settings = _configStore.Load();
        FilePathValidationResult src = _guard.ValidatePath(settings.AllowedFolders, path, requireExisting: true);
        if (!src.IsValid || string.IsNullOrEmpty(src.CanonicalPath))
        {
            return BlockedMutation("delete_file", src.FailureOutcome, src.ErrorMessage ?? "Percorso non valido.");
        }

        if (!src.ExistsAsFile)
        {
            return BlockedMutation("delete_file", FileNavigationOutcome.BlockedInvalidArguments, "L'eliminazione in quarantena supporta solo singoli file.");
        }

        if (_canWriteFolder is not null && !_canWriteFolder(src.CanonicalPath))
        {
            return BlockedMutation("delete_file", FileNavigationOutcome.BlockedNotAuthorized, "La cartella è impostata in sola lettura.");
        }

        try
        {
            long size = new FileInfo(src.CanonicalPath).Length;
            QuarantineOperationResult q = _quarantine.QuarantineFile(src.CanonicalPath, reason);
            if (!q.IsSuccess)
            {
                Audit("delete_file", FileNavigationOutcome.Error, 0, false, false, "QuarantineFailed");
                return new FileMutationResult(false, FileNavigationOutcome.Error, "delete_file", null, null, null, null, q.Message);
            }

            Audit("delete_file", FileNavigationOutcome.Succeeded, 1, false, false, "MovedToQuarantine");
            return new FileMutationResult(true, FileNavigationOutcome.Succeeded, "delete_file", q.RedactedTarget, null, size, q.QuarantineId, q.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Audit("delete_file", FileNavigationOutcome.Error, 0, false, false, ex.GetType().Name);
            return new FileMutationResult(false, FileNavigationOutcome.Error, "delete_file", null, null, null, null, $"Errore spostamento in quarantena: {ex.GetType().Name}.");
        }
    }

    public FileMutationResult RestoreQuarantinedFile(string quarantineId, bool overwrite = false)
    {
        if (IsKillSwitchEngaged())
        {
            return BlockedMutation("restore_quarantined_file", FileNavigationOutcome.BlockedKillSwitch, "Operazione bloccata dallo Stop emergenza.");
        }

        FileNavigationSettings settings = _configStore.Load();
        string tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);

        QuarantineOperationResult result = _quarantine.RestoreFile(quarantineId, originalPath =>
        {
            FilePathValidationResult check = _guard.ValidatePath(settings.AllowedFolders, originalPath, requireExisting: false);
            if (check.IsValid && !string.IsNullOrEmpty(check.CanonicalPath))
            {
                if (_canWriteFolder is not null && !_canWriteFolder(check.CanonicalPath))
                {
                    return (false, null, "La cartella originale è impostata in sola lettura.");
                }

                return (true, check.CanonicalPath, null);
            }

            // Also allow restoring files originally cleaned from user %TEMP% by maintenance.
            string full = Path.GetFullPath(originalPath);
            if (full.StartsWith(tempRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                !FileNavigationPathGuard.IsSensitivePathOrName(full))
            {
                return (true, full, null);
            }

            return (false, null, check.ErrorMessage ?? "La cartella originale non è più autorizzata.");
        }, overwrite);

        FileNavigationOutcome outcome = result.IsSuccess ? FileNavigationOutcome.Succeeded : FileNavigationOutcome.BlockedNotAuthorized;
        Audit("restore_quarantined_file", outcome, result.IsSuccess ? 1 : 0, false, false, result.IsSuccess ? "Restored" : "Failed");
        return new FileMutationResult(result.IsSuccess, outcome, "restore_quarantined_file", null, result.RedactedTarget, null, quarantineId, result.Message);
    }

    public FileMutationResult PurgeQuarantinedFile(string quarantineId, bool confirmPermanent)
    {
        if (IsKillSwitchEngaged())
        {
            return BlockedMutation("purge_quarantined_file", FileNavigationOutcome.BlockedKillSwitch, "Operazione bloccata dallo Stop emergenza.");
        }

        QuarantineOperationResult result = _quarantine.PurgeFile(quarantineId, confirmPermanent);
        FileNavigationOutcome outcome = result.IsSuccess ? FileNavigationOutcome.Succeeded : FileNavigationOutcome.BlockedInvalidArguments;
        Audit("purge_quarantined_file", outcome, result.IsSuccess ? 1 : 0, false, false, result.IsSuccess ? "Purged" : "Rejected");
        return new FileMutationResult(result.IsSuccess, outcome, "purge_quarantined_file", result.RedactedTarget, null, null, quarantineId, result.Message);
    }

    public IReadOnlyList<QuarantineEntryMetadata> ListQuarantinedFiles(int limit = 50, bool includeAll = false)
    {
        Audit("list_quarantine", FileNavigationOutcome.Succeeded, 0, false, false, "Listed");
        return _quarantine.ListEntries(limit, includeAll);
    }

    private FileMutationResult MoveFileInternal(
        string operation,
        FilePathValidationResult src,
        string? destinationPath,
        FileNavigationSettings settings,
        bool overwrite)
    {
        FilePathValidationResult dst = _guard.ValidatePath(settings.AllowedFolders, destinationPath, requireExisting: false);
        if (!dst.IsValid || string.IsNullOrEmpty(dst.CanonicalPath))
        {
            return BlockedMutation(operation, dst.FailureOutcome, dst.ErrorMessage ?? "Percorso destinazione non valido.");
        }

        if (dst.ExistsAsDirectory)
        {
            return BlockedMutation(operation, FileNavigationOutcome.BlockedInvalidArguments, "La destinazione è una cartella esistente.");
        }

        if (dst.ExistsAsFile && !overwrite)
        {
            return BlockedMutation(operation, FileNavigationOutcome.BlockedInvalidArguments, "Il file di destinazione esiste già. Imposta overwrite=true per sostituirlo.");
        }

        if (_canWriteFolder is not null &&
            (!_canWriteFolder(src.CanonicalPath!) || !_canWriteFolder(dst.CanonicalPath)))
        {
            return BlockedMutation(operation, FileNavigationOutcome.BlockedNotAuthorized, "Una delle cartelle coinvolte è impostata in sola lettura.");
        }

        try
        {
            if (src.ExistsAsFile)
            {
                long size = new FileInfo(src.CanonicalPath!).Length;
                File.Move(src.CanonicalPath!, dst.CanonicalPath, overwrite);
                string? secret = SafeGetActiveSecret();
                Audit(operation, FileNavigationOutcome.Succeeded, 1, false, false, "OK");
                return new FileMutationResult(
                    true,
                    FileNavigationOutcome.Succeeded,
                    operation,
                    FileNavigationPathGuard.RedactDisplayPath(src.CanonicalPath!, secret),
                    FileNavigationPathGuard.RedactDisplayPath(dst.CanonicalPath, secret),
                    size,
                    null,
                    operation == "rename_file" ? "File rinominato correttamente." : "File spostato correttamente.");
            }
            else if (src.ExistsAsDirectory)
            {
                if (string.Equals(src.CanonicalPath, src.MatchedAuthorizedRoot, StringComparison.OrdinalIgnoreCase))
                {
                    return BlockedMutation(operation, FileNavigationOutcome.BlockedNotAuthorized, "Non puoi spostare o rinominare una cartella radice autorizzata.");
                }

                Directory.Move(src.CanonicalPath!, dst.CanonicalPath);
                string? secret = SafeGetActiveSecret();
                Audit(operation, FileNavigationOutcome.Succeeded, 1, false, true, "OK");
                return new FileMutationResult(
                    true,
                    FileNavigationOutcome.Succeeded,
                    operation,
                    FileNavigationPathGuard.RedactDisplayPath(src.CanonicalPath!, secret),
                    FileNavigationPathGuard.RedactDisplayPath(dst.CanonicalPath, secret),
                    null,
                    null,
                    operation == "rename_file" ? "Cartella rinominata correttamente." : "Cartella spostata correttamente.");
            }

            return BlockedMutation(operation, FileNavigationOutcome.NotFound, "Percorso sorgente non trovato.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Audit(operation, FileNavigationOutcome.Error, 0, false, src.ExistsAsDirectory, ex.GetType().Name);
            return new FileMutationResult(false, FileNavigationOutcome.Error, operation, null, null, null, null, $"Errore durante l'operazione: {ex.GetType().Name}.");
        }
    }

    private FileMutationResult BlockedMutation(string operation, FileNavigationOutcome outcome, string message)
    {
        Audit(operation, outcome, 0, false, false, outcome.ToString());
        return new FileMutationResult(false, outcome, operation, null, null, null, null, message);
    }

    private static ReadFileResult FailRead(FileNavigationOutcome outcome, string error) =>
        new(false, outcome, null, null, 0, 0, 0, 0, false, error);

    private static bool LooksBinary(byte[] bytes)
    {
        int probe = Math.Min(bytes.Length, FileOperationsDefaults.BinaryProbeBytes);
        for (int i = 0; i < probe; i++)
        {
            if (bytes[i] == 0)
            {
                return true;
            }
        }

        return false;
    }

    private static string DecodeUtf8(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        return Encoding.UTF8.GetString(bytes);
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

    private void Audit(string operation, FileNavigationOutcome outcome, int entryCount, bool wasTruncated, bool isDirectory, string summary) =>
        _auditSink?.AppendFileNavigationAuditEntry(operation, outcome, entryCount, wasTruncated, isDirectory, summary);
}

