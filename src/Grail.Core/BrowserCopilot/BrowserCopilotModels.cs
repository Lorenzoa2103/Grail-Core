using System.Text;
using System.Text.Json;
using Grail.Core.Tools;

namespace Grail.Core.BrowserCopilot;

public static class BrowserCopilotDefaults
{
    public const string ServerId = "playwright";
    public const string OfficialPackageName = "@playwright/mcp";
    public const string OfficialPackageSpec = "@playwright/mcp@latest";
    public const string OfficialExtensionFlag = "--extension";
    // Official pairing channel (microsoft/playwright-mcp extension README):
    // token shown by the extension UI, passed only via child-process environment.
    public const string OfficialExtensionTokenEnvVar = "PLAYWRIGHT_MCP_EXTENSION_TOKEN";
    public const string OfficialExtensionId = "mmlmfjhmonkocbjadbfplnigmagldckm";
    public const string OfficialExtensionName = "Playwright MCP Bridge";
    public const string OfficialExtensionStoreUrl = "https://chromewebstore.google.com/detail/playwright-mcp-bridge/mmlmfjhmonkocbjadbfplnigmagldckm";
    public const string OfficialNodeDownloadUrl = "https://nodejs.org/";
    public const string OfficialDocsUrl = "https://github.com/microsoft/playwright-mcp";
    public const string ConfigFileName = "config.json";
    public const int MaxTimelineEntries = 50;
    public const int MaxFieldsPerPage = 60;
    public const int MaxButtonsPerPage = 40;
    public const int MaxUntrustedSummaryChars = 3200;

    public static string GetDefaultBaseDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Grail",
            "browser-copilot");

    public static string GetDefaultRuntimeDirectory() =>
        Path.Combine(GetDefaultBaseDirectory(), "mcp");

    public static string GetDefaultConfigPath() =>
        Path.Combine(GetDefaultBaseDirectory(), ConfigFileName);
}

public enum BrowserCopilotReadinessState
{
    MissingNode,
    MissingPlaywrightMcp,
    MissingExtension,
    ReadyToConnect,
    Connected,
    BlockedByKillSwitch
}

public enum BrowserCopilotConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    PausedPrivacy,
    BlockedByKillSwitch,
    Error
}

public enum BrowserActionStatus
{
    Pending,
    Running,
    Completed,
    BlockedPrivacy,
    BlockedCaptcha,
    BlockedByPolicy,
    StoppedByUser,
    BlockedKillSwitch,
    Failed
}

public enum BrowserCopilotOutcome
{
    Ok,
    NotConnected,
    NotReady,
    BlockedKillSwitch,
    BlockedPrivacy,
    BlockedCaptcha,
    BlockedSensitiveField,
    BlockedPolicy,
    BlockedByPolicy,
    BlockedInvalidArguments,
    BlockedUnauthorizedFolder,
    StoppedByUser,
    Failed,
    MissingExtensionToken
}

public sealed record BrowserCopilotSettings(
    bool Enabled = false,
    string? AuthorizedDownloadFolder = null,
    string? BrowserProfileDirName = null,
    bool RequirePreviewBeforeFill = true)
{
    public static readonly BrowserCopilotSettings Default = new();

    public BrowserCopilotSettings Normalize() => new(
        Enabled: Enabled,
        AuthorizedDownloadFolder: string.IsNullOrWhiteSpace(AuthorizedDownloadFolder)
            ? null
            : AuthorizedDownloadFolder.Trim(),
        BrowserProfileDirName: string.IsNullOrWhiteSpace(BrowserProfileDirName)
            ? null
            : BrowserProfileDirName.Trim(),
        // Always enforced true: preview before fill is a non-negotiable safety invariant.
        RequirePreviewBeforeFill: true);
}

public sealed record BrowserEnvironmentStatus(
    bool NodeInstalled,
    string? NodeExecutablePath,
    string? NodeVersion,
    string? NpmCliScriptPath,
    string? NpxCliScriptPath,
    bool PlaywrightMcpInstalled,
    string? PlaywrightMcpCliPath,
    string? PlaywrightMcpVersion,
    bool ExtensionInstalled,
    IReadOnlyList<string> DetectedBrowsers,
    BrowserCopilotReadinessState ReadinessState,
    string HonestStatusSummary,
    string ExactMcpCommandPreview);

public sealed record BrowserInstallResult(
    bool IsSuccess,
    string? InstalledVersion,
    string? CliPath,
    string Message,
    string? ExactCommandUsed = null);

public sealed record BrowserGrantedTab(
    int Index,
    string Title,
    string Url,
    bool IsCurrent);

public sealed record BrowserPageField(
    string Ref,
    string Role,
    string Label,
    string? CurrentValueRedacted,
    bool IsSensitive,
    string? SensitiveReason,
    bool IsRequired = false,
    string? AccessibleName = null,
    string? ContextLabel = null,
    IReadOnlyList<string>? MatchHints = null,
    string? GroupLabel = null,
    IReadOnlyList<string>? Options = null,
    double? NumericMin = null,
    double? NumericMax = null)
{
    /// <summary>
    /// Segnali usati per abbinare il campo a una richiesta: nome
    /// accessibile, testo vicino nello snapshot, placeholder e attributi
    /// HTML rilevanti quando Playwright MCP li espone. La sola etichetta
    /// resta il segnale di riserva per snapshot vecchi o minimali.
    /// </summary>
    public IReadOnlyList<string> EffectiveMatchHints =>
        MatchHints is { Count: > 0 } ? MatchHints : [Label];

    /// <summary>Opzioni note di combobox/listbox lette nello snapshot fresco.</summary>
    public IReadOnlyList<string> EffectiveOptions => Options ?? [];
}

public sealed record BrowserPageButton(
    string Ref,
    string Role,
    string Label,
    bool IsHighRiskAction,
    string? HighRiskReason);

public sealed record BrowserPageSnapshot(
    DateTimeOffset CapturedUtc,
    string PageTitle,
    string PageUrl,
    IReadOnlyList<BrowserGrantedTab> GrantedTabs,
    IReadOnlyList<BrowserPageField> Fields,
    IReadOnlyList<BrowserPageButton> Buttons,
    bool HasCaptcha,
    string? CaptchaReason,
    bool HasSensitiveFields,
    bool PrivacyPauseTriggered,
    string UntrustedDataBoundaryNotice,
    string SafeSummaryText,
    int RawSnapshotLength);

public sealed record BrowserFormFieldProposal(
    string FieldRef,
    string FieldLabel,
    string FieldType,
    string? ProposedValue,
    string SourceLabel,
    bool IsBlockedSensitive,
    string? BlockedReason,
    bool IsApproved,
    IReadOnlyList<string>? MatchHints = null,
    string? RequestedLabel = null);

public sealed record BrowserFormFillPlan(
    string PlanId,
    DateTimeOffset CreatedUtc,
    string PageTitle,
    string PageUrl,
    IReadOnlyList<BrowserFormFieldProposal> Proposals,
    bool HasCaptcha,
    string? CaptchaReason,
    bool HasBlockedSensitiveFields,
    IReadOnlyList<BrowserPageButton> SubmitButtons,
    string PreviewMarkdown);

public sealed record BrowserActionTimelineEntry(
    string ActionId,
    DateTimeOffset TimestampUtc,
    string Operation,
    string Label,
    BrowserActionStatus Status,
    ToolRiskLevel RiskLevel,
    string Summary);

public sealed record BrowserActionResult(
    bool IsSuccess,
    BrowserCopilotOutcome Outcome,
    string Message,
    string? OutputText = null,
    BrowserPageSnapshot? Snapshot = null,
    BrowserFormFillPlan? Plan = null,
    int AffectedFieldCount = 0);

public sealed record BrowserCopilotStatusSnapshot(
    BrowserCopilotConnectionState ConnectionState,
    BrowserEnvironmentStatus Environment,
    int ConnectedToolCount,
    int GrantedTabsCount,
    string? ActivePageTitle,
    string? ActivePageUrl,
    bool IsActionRunning,
    string? ActiveActionLabel,
    string StatusMessage,
    string BadgeText,
    bool ShowTopBarBadge,
    // Task 67: presence only, never the token value. Task 68 simplified
    // Strumenti card can bind Collega/stato/token to this same snapshot.
    bool HasSavedExtensionToken = false,
    // Task 73: true only after a live browser_tabs probe reached the
    // extension; MCP handshake/tools-list alone never counts as connected.
    bool ExtensionVerified = false);

/// <summary>Stato (mai il valore) del token estensione Playwright.</summary>
public sealed record BrowserExtensionTokenStatus(
    bool IsConfigured,
    string Message);

public sealed record BrowserCopilotAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string Operation,
    string Outcome,
    int TabCount,
    int FieldCount,
    string RiskLevel,
    bool PrivacyPaused,
    string ReasonCode,
    string Summary);

public interface IBrowserCopilotAuditSink
{
    void RecordBrowserCopilotAudit(
        string operation,
        string outcome,
        int tabCount,
        int fieldCount,
        string riskLevel,
        bool privacyPaused,
        string reasonCode,
        string summary);
}

public interface IBrowserCopilotEnvironmentProbe
{
    BrowserEnvironmentStatus InspectEnvironment(string? authorizedDownloadFolder = null, string? profileDirName = null);
    Task<BrowserInstallResult> InstallPlaywrightMcpAsync(CancellationToken cancellationToken = default);
    bool TryOpenOfficialExtensionStore(out string message);
    bool TryOpenOfficialNodeDownload(out string message);
}

public sealed class BrowserCopilotConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly Lock _sync = new();

    public string ConfigPath { get; }

    public BrowserCopilotConfigStore(string? configPath = null)
    {
        ConfigPath = string.IsNullOrWhiteSpace(configPath)
            ? BrowserCopilotDefaults.GetDefaultConfigPath()
            : configPath;
    }

    public BrowserCopilotSettings Load()
    {
        lock (_sync)
        {
            if (!File.Exists(ConfigPath))
            {
                return BrowserCopilotSettings.Default;
            }

            try
            {
                string json = File.ReadAllText(ConfigPath, Encoding.UTF8);
                BrowserCopilotSettings? parsed = JsonSerializer.Deserialize<BrowserCopilotSettings>(json, JsonOptions);
                return (parsed ?? BrowserCopilotSettings.Default).Normalize();
            }
            catch
            {
                return BrowserCopilotSettings.Default;
            }
        }
    }

    public BrowserCopilotSettings Save(BrowserCopilotSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        BrowserCopilotSettings normalized = settings.Normalize();

        lock (_sync)
        {
            string? dir = Path.GetDirectoryName(ConfigPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string temp = ConfigPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(normalized, JsonOptions), Utf8NoBom);
            File.Move(temp, ConfigPath, overwrite: true);
        }

        return normalized;
    }
}

