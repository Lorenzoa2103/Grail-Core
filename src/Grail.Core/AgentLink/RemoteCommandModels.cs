using System.Text.Json.Serialization;
using Grail.Core.Policy;

namespace Grail.Core.AgentLink;

public enum RemoteChannelState
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting,
    PausedKillSwitch,
    Revoked,
    Error
}

public sealed record RemoteChannelStatus(
    RemoteChannelState State,
    string Message,
    DateTimeOffset? LastConnectedUtc = null,
    DateTimeOffset? LastHeartbeatUtc = null,
    DateTimeOffset? LastCommandUtc = null,
    int ConsecutiveErrors = 0,
    int? NextRetrySeconds = null,
    int ExecutedCount = 0)
{
    public static RemoteChannelStatus Disconnected { get; } = new(
        RemoteChannelState.Disconnected,
        "Canale remoto non attivo.");
}

public enum RemoteConfirmationTier
{
    SafeNoConfirmation,
    RiskyWhatsAppConfirmation,
    IrreversibleLocalOnlyConfirmation
}

public sealed record RemoteCommandEnvelope(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("tool_name")] string ToolName,
    [property: JsonPropertyName("arguments_json")] string ArgumentsJson,
    [property: JsonPropertyName("arguments_sha256")] string ArgumentsSha256,
    [property: JsonPropertyName("nonce")] string Nonce,
    [property: JsonPropertyName("signature")] string Signature,
    [property: JsonPropertyName("whatsapp_confirmed")] bool WhatsAppConfirmed,
    [property: JsonPropertyName("whatsapp_confirmation_ref")] string? WhatsAppConfirmationRef,
    [property: JsonPropertyName("issued_utc")] DateTimeOffset IssuedUtc,
    [property: JsonPropertyName("expires_utc")] DateTimeOffset ExpiresUtc)
{
    public bool IsExpiredAt(DateTimeOffset utcNow) => ExpiresUtc.ToUniversalTime() <= utcNow.ToUniversalTime();
}

public sealed record AgentLinkLongPollResponseDto(
    [property: JsonPropertyName("commands")] IReadOnlyList<RemoteCommandEnvelope>? Commands,
    [property: JsonPropertyName("replies")] IReadOnlyList<AgentLinkReply>? Replies,
    [property: JsonPropertyName("server_utc")] DateTimeOffset? ServerUtc,
    [property: JsonPropertyName("has_more")] bool HasMore,
    [property: JsonPropertyName("screen_lease_active")] bool ScreenLeaseActive = false);

public sealed record AgentLinkLongPollResult(
    bool IsSuccess,
    AgentLinkErrorKind ErrorKind,
    string Message,
    IReadOnlyList<RemoteCommandEnvelope> Commands,
    IReadOnlyList<AgentLinkReply> Replies,
    int? HttpStatusCode = null,
    int? RetryAfterSeconds = null,
    bool ScreenLeaseActive = false);

public sealed record RemoteCommandResultPayload(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("confirmation_tier")] string ConfirmationTier,
    [property: JsonPropertyName("policy_decision")] string PolicyDecision,
    [property: JsonPropertyName("whatsapp_summary")] string WhatsAppSummary,
    [property: JsonPropertyName("dashboard_detail")] string DashboardDetail,
    [property: JsonPropertyName("error_code")] string? ErrorCode,
    [property: JsonPropertyName("duration_ms")] long DurationMs);

public sealed record RemoteCommandExecutionEvent(
    string CommandId,
    string ToolName,
    string Status,
    RemoteConfirmationTier ConfirmationTier,
    PolicyDecision PolicyDecision,
    string WhatsAppSummary,
    string DashboardDetail,
    string? ErrorCode,
    long DurationMs,
    DateTimeOffset TimestampUtc);
