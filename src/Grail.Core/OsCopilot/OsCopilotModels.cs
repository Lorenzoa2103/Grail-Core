namespace Grail.Core.OsCopilot;

public static class OsCopilotDefaults
{
    public const int DefaultVolumeStep = 10;
    public const int MinVolumeStep = 1;
    public const int MaxVolumeStep = 50;
    public const int DefaultMaxWindows = 25;
    public const int HardMaxWindows = 60;
    public const int MaxWindowTitleChars = 160;
    public const int MaxMediaTextChars = 140;
    public const int MaxSnippetChars = 320;
    public const int MaxNaturalWriteChars = 256 * 1024;
    public const int PendingPreviewTtlMinutes = 5;
    public const string BadgeLabel = "Grail · Co-pilota OS";

    /// <summary>
    /// Closed allowlist of safe non-executable document/media/text extensions that can be opened
    /// via the official Windows file association API (ShellExecuteExW). Executables, scripts, shortcuts,
    /// and registry files are always blocked.
    /// </summary>
    public static readonly IReadOnlySet<string> SafeOpenDocumentExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".csv", ".tsv", ".json", ".xml", ".yaml", ".yml", ".ini", ".log", ".rtf",
        ".doc", ".docx", ".odt", ".xls", ".xlsx", ".ods", ".ppt", ".pptx", ".odp", ".pdf",
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".svg", ".ico",
        ".mp3", ".wav", ".flac", ".m4a", ".ogg", ".mp4", ".mkv", ".webm", ".avi",
        ".cs", ".py", ".ts", ".css", ".html", ".htm", ".sql"
    };

    /// <summary>
    /// Explicitly blocked executable/script/shortcut extensions (defense-in-depth on top of SafeOpenDocumentExtensions).
    /// </summary>
    public static readonly IReadOnlySet<string> BlockedExecutableExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
        ".msi", ".msp", ".msu", ".com", ".scr", ".pif", ".cpl", ".hta", ".lnk", ".url", ".reg", ".inf",
        ".dll", ".sys", ".jar", ".appref-ms", ".scf"
    };

    /// <summary>
    /// Critical Windows processes that must never be closed by OS Co-pilot window/app controls.
    /// </summary>
    public static readonly IReadOnlySet<string> ProtectedSystemProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "smss", "csrss", "wininit", "services", "lsass", "lsm",
        "svchost", "winlogon", "dwm", "fontdrvhost", "sihost", "ctfmon", "taskhostw",
        "searchhost", "startmenuexperiencehost", "shellexperiencehost", "securityhealthsystray"
    };

    /// <summary>
    /// Shells and script interpreters that are never allowed in the app launch allowlist.
    /// </summary>
    public static readonly IReadOnlySet<string> ForbiddenShellNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "cmd.exe", "powershell", "powershell.exe", "pwsh", "pwsh.exe",
        "bash", "bash.exe", "sh", "sh.exe", "wsl", "wsl.exe",
        "wscript", "wscript.exe", "cscript", "cscript.exe", "mshta", "mshta.exe",
        "regedit", "regedit.exe", "rundll32", "rundll32.exe", "mmc", "mmc.exe"
    };
}

public enum OsMediaAction
{
    GetStatus,
    NextTrack,
    PreviousTrack,
    PlayPause,
    Play,
    Pause,
    VolumeUp,
    VolumeDown,
    SetVolume,
    Mute,
    Unmute,
    ToggleMute
}

public sealed record OsMediaStatus(
    bool HasActiveSession,
    string PlaybackStatus,
    string? Title,
    string? Artist,
    string? Album,
    string? SourceApp,
    int? VolumePercent,
    bool? IsMuted,
    string OfficialApiUsed);

public sealed record OsMediaBackendActionResult(
    bool IsSuccess,
    string OfficialApiUsed,
    OsMediaStatus? Status,
    string Message);

public sealed record OsMediaResult(
    bool IsSuccess,
    string Outcome,
    OsMediaAction Action,
    string OfficialApiUsed,
    OsMediaStatus? Status,
    string Message);

public interface IOsMediaBackend
{
    Task<OsMediaStatus> GetStatusAsync(CancellationToken cancellationToken = default);
    Task<OsMediaBackendActionResult> ExecuteActionAsync(
        OsMediaAction action,
        int? volumePercent,
        int volumeStep,
        CancellationToken cancellationToken = default);
}

public sealed record OsAppEntry(
    string Key,
    string DisplayName,
    string ExecutableName,
    string ProcessName,
    string[] Aliases,
    string[] AdditionalProcessNames,
    bool RequireConfirmationToOpen = false,
    string? LaunchUri = null);

public static class OsAppCatalog
{
    public static readonly IReadOnlyList<OsAppEntry> Entries =
    [
        new("notepad", "Blocco note", "notepad.exe", "notepad", ["notepad", "blocco note", "blocconote"], []),
        new("calc", "Calcolatrice", "calc.exe", "calculatorapp", ["calc", "calcolatrice", "calculator"], ["calculator", "win32calc"]),
        new("mspaint", "Paint", "mspaint.exe", "mspaint", ["mspaint", "paint"], []),
        new("explorer", "Esplora file", "explorer.exe", "explorer", ["explorer", "esplora file", "esplora risorse", "file explorer"], []),
        new("taskmgr", "Gestione attività", "taskmgr.exe", "taskmgr", ["taskmgr", "task manager", "gestione attività", "gestione attivita"], []),
        new("snippingtool", "Strumento di cattura", "snippingtool.exe", "snippingtool", ["snippingtool", "snipping tool", "strumento di cattura", "cattura schermo"], ["screenclippinghost"]),
        new("mstsc", "Desktop remoto", "mstsc.exe", "mstsc", ["mstsc", "desktop remoto", "remote desktop"], [], RequireConfirmationToOpen: true),
        new("edge", "Microsoft Edge", "msedge.exe", "msedge", ["edge", "microsoft edge", "msedge"], []),
        new("chrome", "Google Chrome", "chrome.exe", "chrome", ["chrome", "google chrome"], []),
        new("spotify", "Spotify", "Spotify.exe", "spotify", ["spotify"], []),
        new("vscode", "Visual Studio Code", "Code.exe", "code", ["vscode", "vs code", "visual studio code", "code"], []),
        new("word", "Microsoft Word", "WINWORD.EXE", "winword", ["word", "microsoft word", "winword"], []),
        new("excel", "Microsoft Excel", "EXCEL.EXE", "excel", ["excel", "microsoft excel"], []),
        // Fotocamera Windows: protocollo ufficiale microsoft.windows.camera:, conferma obbligatoria (webcam).
        new("fotocamera", "Fotocamera", "microsoft.windows.camera:", "WindowsCamera", ["fotocamera", "camera", "webcam", "windows camera"], [], RequireConfirmationToOpen: true, LaunchUri: "microsoft.windows.camera:")
    ];

    public static bool TryResolve(string? query, out OsAppEntry? entry)
    {
        entry = null;
        if (string.IsNullOrWhiteSpace(query))
        {
            return false;
        }

        string clean = query.Trim().Trim('"', '\'', '.', '!', '?');
        if (OsCopilotDefaults.ForbiddenShellNames.Contains(clean))
        {
            return false;
        }

        foreach (OsAppEntry candidate in Entries)
        {
            if (string.Equals(candidate.Key, clean, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(candidate.DisplayName, clean, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(candidate.ExecutableName, clean, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(candidate.ProcessName, clean, StringComparison.OrdinalIgnoreCase) ||
                candidate.Aliases.Any(a => string.Equals(a, clean, StringComparison.OrdinalIgnoreCase)) ||
                candidate.AdditionalProcessNames.Any(p => string.Equals(p, clean, StringComparison.OrdinalIgnoreCase)))
            {
                entry = candidate;
                return true;
            }
        }

        return false;
    }

    public static bool IsProcessAllowlisted(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return false;
        }

        string clean = processName.Trim();
        if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            clean = clean[..^4];
        }

        return Entries.Any(e =>
            string.Equals(e.ProcessName, clean, StringComparison.OrdinalIgnoreCase) ||
            e.AdditionalProcessNames.Any(p => string.Equals(p, clean, StringComparison.OrdinalIgnoreCase)));
    }

    public static string FormatAllowedKeys() =>
        string.Join(", ", Entries.Select(e => e.Key));
}

public enum OsWindowState
{
    Normal,
    Maximized,
    Minimized
}

public enum OsWindowAction
{
    Focus,
    Maximize,
    Minimize,
    Restore,
    SnapLeft,
    SnapRight,
    SnapSideBySide,
    Close
}

public sealed record OsWindowSnapshot(
    long WindowHandle,
    int ProcessId,
    string ProcessName,
    string Title,
    string ClassName,
    OsWindowState State,
    bool IsForeground,
    bool HasUnsavedChanges,
    string? UnsavedReason,
    int Left,
    int Top,
    int Width,
    int Height,
    double? MemoryMb = null,
    double? CpuPercent = null);

public sealed record OsAppLaunchBackendResult(
    bool IsSuccess,
    int? ProcessId,
    string OfficialApiUsed,
    string Message);

public sealed record OsAppLaunchResult(
    bool IsSuccess,
    string Outcome,
    string AppKey,
    string DisplayName,
    int? ProcessId,
    string OfficialApiUsed,
    string Message);

public sealed record OsWindowBackendActionResult(
    bool IsSuccess,
    string OfficialApiUsed,
    string Message);

public sealed record OsWindowActionResult(
    bool IsSuccess,
    string Outcome,
    OsWindowAction Action,
    OsWindowSnapshot? TargetWindow,
    OsWindowSnapshot? SecondaryWindow,
    bool RequiredConfirmation,
    bool HadUnsavedWarning,
    string OfficialApiUsed,
    string Message);

public sealed record OsWindowListResult(
    bool IsSuccess,
    string Outcome,
    IReadOnlyList<OsWindowSnapshot> Windows,
    bool WasTruncated,
    string OfficialApiUsed,
    string Message);

public sealed record OsCameraCloseResult(
    bool IsSuccess,
    string Outcome,
    bool WasRunning,
    bool IsRunningAfter,
    string OfficialApiUsed,
    string Message);

/// <summary>
/// Task 64: riconosce SOLO la finestra dell'app Fotocamera di Windows.
/// Il processo è WindowsCamera; la finestra UWP è ospitata da
/// ApplicationFrameHost con titolo esatto Fotocamera/Camera. Mai match
/// generici su titolo o processo: nessun altro processo viene toccato.
/// </summary>
public static class OsCameraWindowMatcher
{
    public const string CameraProcessName = "WindowsCamera";

    private static readonly IReadOnlySet<string> CameraWindowTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Fotocamera", "Camera", "Windows Camera", "Fotocamera di Windows"
    };

    public static bool IsCameraWindow(OsWindowSnapshot window)
    {
        string process = (window.ProcessName ?? string.Empty).Trim();
        if (process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            process = process[..^4];
        }

        if (string.Equals(process, CameraProcessName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return string.Equals(process, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) &&
               CameraWindowTitles.Contains((window.Title ?? string.Empty).Trim());
    }
}

public interface IOsWindowBackend
{
    IReadOnlyList<OsWindowSnapshot> ListWindows(string? query, int maxWindows);
    OsWindowSnapshot? GetWindow(long windowHandle);
    OsAppLaunchBackendResult LaunchAllowlistedApp(OsAppEntry app);
    OsWindowBackendActionResult PerformWindowAction(long windowHandle, OsWindowAction action, long? secondaryWindowHandle = null);

    /// <summary>Finestre Fotocamera (Task 64). Default: filtro su ListWindows.</summary>
    IReadOnlyList<OsWindowSnapshot> FindCameraWindows() =>
        ListWindows(null, OsCopilotDefaults.HardMaxWindows)
            .Where(OsCameraWindowMatcher.IsCameraWindow)
            .ToList();

    /// <summary>Processo in esecuzione per nome esatto (Task 64).</summary>
    bool IsProcessRunning(string processName) => false;

    /// <summary>Chiusura pulita via finestra principale del processo esatto;
    /// mai kill generico. Default: non supportato.</summary>
    OsWindowBackendActionResult CloseProcessMainWindows(string processName) =>
        new(false, "process_main_window", "Chiusura pulita del processo non supportata da questo backend.");
}

public enum OsFileWriteMode
{
    Write,
    Append,
    Create
}

public sealed record OsFileOpenBackendResult(
    bool IsSuccess,
    int? ProcessId,
    string OfficialApiUsed,
    string Message);

public interface IOsFileOpenerBackend
{
    OsFileOpenBackendResult OpenDocumentFile(string canonicalFilePath);
}

public sealed record OsFileEditPreview(
    string ProposalId,
    string ConversationId,
    OsFileWriteMode Mode,
    string DisplayPath,
    string CanonicalPath,
    bool ExistedBefore,
    string RawTextToApply,
    string TextToApplyRedacted,
    string BeforeSnippetRedacted,
    string AfterSnippetRedacted,
    bool OpenAfterWrite,
    bool RequiresConfirmation,
    DateTimeOffset CreatedUtc,
    DateTimeOffset ExpiresUtc);

public sealed record OsFileActionResult(
    bool IsSuccess,
    string Outcome,
    string Operation,
    string? DisplayPath,
    string? UndoRunId,
    bool UndoAvailable,
    bool OpenedAfter,
    bool PendingConfirmation,
    OsFileEditPreview? Preview,
    IReadOnlyList<string>? CandidateDisplayPaths,
    string OfficialApiUsed,
    string Message);

public enum OsNaturalCommandKind
{
    None,
    MediaAction,
    ListWindows,
    OpenApp,
    WindowAction,
    OpenFile,
    SearchAndOpenFile,
    WriteOrAppendFile,
    CreateDocument,
    RenameFile,
    ConfirmPendingFileEdit,
    CancelPendingFileEdit,
    UndoLastAction
}

public sealed record OsNaturalCommandMatch(
    OsNaturalCommandKind Kind,
    OsMediaAction MediaAction = OsMediaAction.GetStatus,
    int? VolumePercent = null,
    int VolumeStep = OsCopilotDefaults.DefaultVolumeStep,
    OsWindowAction WindowAction = OsWindowAction.Focus,
    string? Target = null,
    string? SecondaryTarget = null,
    OsFileWriteMode FileWriteMode = OsFileWriteMode.Append,
    string? TextContent = null,
    bool OpenAfterWrite = false,
    string? FolderHint = null,
    bool UseLastReferencedFile = false)
{
    public static OsNaturalCommandMatch None { get; } = new(OsNaturalCommandKind.None);
}

public sealed record OsCopilotNaturalCommandResult(
    bool Matched,
    string ReplyText,
    string BadgeLabel,
    Agent.AgentRunSnapshot? AgentRun = null,
    string? UndoGroupId = null)
{
    public static OsCopilotNaturalCommandResult NotMatched { get; } = new(
        Matched: false,
        ReplyText: string.Empty,
        BadgeLabel: OsCopilotDefaults.BadgeLabel);
}

public sealed record OsCopilotAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string Category,
    string Operation,
    string TriggerSource,
    string RiskLevel,
    string Outcome,
    string? TargetHash,
    bool HadUnsavedWarning,
    bool UsedUndoSnapshot,
    string OfficialApi,
    string Summary);

/// <summary>
/// Metadata-only audit sink for Task 41 OS Co-pilot actions (never stores file content, written text, raw paths, or secrets).
/// </summary>
public interface IOsCopilotAuditSink
{
    void RecordOsCopilotAudit(
        string category,
        string operation,
        string triggerSource,
        string riskLevel,
        string outcome,
        string? targetHash,
        bool hadUnsavedWarning,
        bool usedUndoSnapshot,
        string officialApi,
        string summary);
}
