using System.Text.Json.Serialization;
using Grail.Core.Chat;
using Grail.Core.Policy;
using Grail.Core.Sync;

namespace Grail.Core.AgentLink;

public enum AgentLinkApiKeySource
{
    None,
    EnvironmentVariable,
    Dpapi
}

public sealed record AgentLinkApiKeyResolution(
    string? ApiKey,
    AgentLinkApiKeySource Source)
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);

    public override string ToString() => $"AgentLinkApiKeyResolution {{ Source = {Source}, IsConfigured = {IsConfigured} }}";
}

public sealed record AgentLinkSettings(
    [property: JsonPropertyName("enabled")] bool Enabled,
    [property: JsonPropertyName("backend_base_url")] string BackendBaseUrl,
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("poll_interval_seconds")] int PollIntervalSeconds = 60,
    [property: JsonPropertyName("auto_poll_enabled")] bool AutoPollEnabled = false)
{
    public const int MinPollIntervalSeconds = 15;
    public const int MaxPollIntervalSeconds = 3600;
    public const int DefaultPollIntervalSeconds = 60;
    public const string DefaultDeviceId = "primary-pc";

    public static AgentLinkSettings Default { get; } = new(
        Enabled: false,
        BackendBaseUrl: string.Empty,
        DeviceId: DefaultDeviceId,
        PollIntervalSeconds: DefaultPollIntervalSeconds,
        AutoPollEnabled: false);

    [JsonIgnore]
    public bool HasValidBaseUrl =>
        !string.IsNullOrWhiteSpace(BackendBaseUrl) &&
        Uri.TryCreate(BackendBaseUrl.Trim(), UriKind.Absolute, out Uri? uri) &&
        (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase));

    [JsonIgnore]
    public bool IsConfigured =>
        Enabled &&
        HasValidBaseUrl &&
        !string.IsNullOrWhiteSpace(DeviceId);

    /// <summary>
    /// True only when the connection is enabled and automatic listening is on.
    /// Persisted settings are normalized so Enabled implies AutoPollEnabled; this
    /// property keeps status checks honest for any in-memory/manual state too.
    /// </summary>
    [JsonIgnore]
    public bool IsListening => Enabled && AutoPollEnabled;
}

public enum AgentLinkErrorKind
{
    None,
    Disabled,
    NotConfigured,
    KillSwitchActive,
    SecretOrCleartextBlocked,
    Unauthorized,
    Revoked,
    Forbidden,
    RateLimited,
    Expired,
    InvalidPayload,
    NetworkError,
    ServerError,
    PolicyDenied
}

public sealed record AgentLinkEncryptedReportPayload(
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("envelope")] EncryptedReportEnvelope Envelope);

public sealed record AgentLinkReportSummaryPayload(
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("severity")] string Severity,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("summary")] string Summary,
    [property: JsonPropertyName("report_sequence")] int? ReportSequence,
    [property: JsonPropertyName("chain_hash_prefix")] string? ChainHashPrefix);

public sealed record AgentLinkMessagePayload(
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("subject")] string Subject,
    [property: JsonPropertyName("body")] string Body,
    [property: JsonPropertyName("correlation_id")] string? CorrelationId);

public sealed record AgentLinkReplyAckPayload(
    [property: JsonPropertyName("outcome")] string Outcome);

public sealed record AgentLinkRevokeKeyPayload(
    [property: JsonPropertyName("key_id")] string? KeyId,
    [property: JsonPropertyName("reason")] string? Reason);

public sealed record AgentLinkReply(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("in_reply_to_id")] string? InReplyToId,
    [property: JsonPropertyName("target_device_id")] string TargetDeviceId,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("instruction")] string Instruction,
    [property: JsonPropertyName("requires_local_confirmation")] bool RequiresLocalConfirmation,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("outcome")] string? Outcome,
    [property: JsonPropertyName("created_utc")] DateTimeOffset CreatedUtc,
    [property: JsonPropertyName("expires_utc")] DateTimeOffset ExpiresUtc,
    [property: JsonPropertyName("acknowledged_utc")] DateTimeOffset? AcknowledgedUtc)
{
    public bool IsExpiredAt(DateTimeOffset utcNow) => ExpiresUtc.ToUniversalTime() <= utcNow.ToUniversalTime();

    public bool IsHighRiskOrRequiresConfirmation =>
        RequiresLocalConfirmation ||
        string.Equals(Kind, "task_suggestion", StringComparison.OrdinalIgnoreCase);
}

public sealed record AgentLinkOperationResult(
    bool IsSuccess,
    AgentLinkErrorKind ErrorKind,
    string Message,
    int? HttpStatusCode = null,
    string? ResourceId = null,
    int? RetryAfterSeconds = null);

public sealed record AgentLinkPollResult(
    bool IsSuccess,
    AgentLinkErrorKind ErrorKind,
    string Message,
    IReadOnlyList<AgentLinkReply> Replies,
    int ExpiredDroppedCount = 0,
    int? HttpStatusCode = null,
    int? RetryAfterSeconds = null);

public sealed record AgentLinkGuidanceExecutionResult(
    bool IsSuccess,
    string Outcome,
    AgentLinkErrorKind ErrorKind,
    PolicyDecision? PolicyDecision,
    string Message,
    bool AcknowledgedOnBackend = false,
    ChatTurnResult? ChatTurn = null);

public sealed record AgentLinkAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string Operation,
    string TriggerSource,
    bool IsSuccess,
    int? HttpStatusCode,
    string? MessageId,
    string? Outcome,
    int ItemsCount,
    string Summary);
