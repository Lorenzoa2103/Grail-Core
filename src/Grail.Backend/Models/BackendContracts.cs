using System.Text.Json.Serialization;
using Grail.Core.Sync;

namespace Grail.Backend.Models;

public static class ApiKeyRoles
{
    public const string Client = "client";
    public const string AgentLink = "agentlink";
}

public sealed record EncryptedReportUploadRequest(
    [property: JsonPropertyName("device_id")] string? DeviceId,
    [property: JsonPropertyName("envelope")] EncryptedReportEnvelope? Envelope);

public sealed record EncryptedReportMetadataDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("sequence")] int Sequence,
    [property: JsonPropertyName("snapshot_id")] string SnapshotId,
    [property: JsonPropertyName("format_version")] string FormatVersion,
    [property: JsonPropertyName("captured_utc")] DateTimeOffset CapturedUtc,
    [property: JsonPropertyName("received_utc")] DateTimeOffset ReceivedUtc,
    [property: JsonPropertyName("content_sha256")] string ContentSha256,
    [property: JsonPropertyName("previous_chain_hash")] string PreviousChainHash,
    [property: JsonPropertyName("chain_hash")] string ChainHash,
    [property: JsonPropertyName("payload_bytes")] int PayloadBytes);

public sealed record EncryptedReportRecordDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("received_utc")] DateTimeOffset ReceivedUtc,
    [property: JsonPropertyName("envelope")] EncryptedReportEnvelope Envelope);

public sealed record AgentLinkReportRequest(
    [property: JsonPropertyName("device_id")] string? DeviceId,
    [property: JsonPropertyName("kind")] string? Kind,
    [property: JsonPropertyName("severity")] string? Severity,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("summary")] string? Summary,
    [property: JsonPropertyName("report_sequence")] int? ReportSequence,
    [property: JsonPropertyName("chain_hash_prefix")] string? ChainHashPrefix);

public sealed record AgentLinkMessageRequest(
    [property: JsonPropertyName("device_id")] string? DeviceId,
    [property: JsonPropertyName("subject")] string? Subject,
    [property: JsonPropertyName("body")] string? Body,
    [property: JsonPropertyName("correlation_id")] string? CorrelationId);

public sealed record AgentLinkInboxItemDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("item_type")] string ItemType,
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("severity")] string Severity,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("body")] string Body,
    [property: JsonPropertyName("report_sequence")] int? ReportSequence,
    [property: JsonPropertyName("chain_hash_prefix")] string? ChainHashPrefix,
    [property: JsonPropertyName("correlation_id")] string? CorrelationId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("created_utc")] DateTimeOffset CreatedUtc,
    [property: JsonPropertyName("read_utc")] DateTimeOffset? ReadUtc);

public sealed record AgentLinkReplyRequest(
    [property: JsonPropertyName("in_reply_to_id")] string? InReplyToId,
    [property: JsonPropertyName("target_device_id")] string? TargetDeviceId,
    [property: JsonPropertyName("kind")] string? Kind,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("instruction")] string? Instruction,
    [property: JsonPropertyName("requires_local_confirmation")] bool? RequiresLocalConfirmation,
    [property: JsonPropertyName("expires_utc")] DateTimeOffset? ExpiresUtc);

public sealed record AgentLinkReplyDto(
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
    [property: JsonPropertyName("acknowledged_utc")] DateTimeOffset? AcknowledgedUtc);

public sealed record AgentLinkReplyAckRequest(
    [property: JsonPropertyName("outcome")] string? Outcome);

public sealed record AgentLinkWakeRequest(
    [property: JsonPropertyName("device_id")] string? DeviceId,
    [property: JsonPropertyName("channel")] string? Channel,
    [property: JsonPropertyName("reason")] string? Reason);

public sealed record AgentLinkWakeOutcomeRequest(
    [property: JsonPropertyName("outcome")] string? Outcome,
    [property: JsonPropertyName("note")] string? Note);

public sealed record AgentLinkWakeRecordDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("channel")] string Channel,
    [property: JsonPropertyName("delivery_mode")] string DeliveryMode,
    [property: JsonPropertyName("magic_packet_sent")] bool MagicPacketSent,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("reason")] string? Reason,
    [property: JsonPropertyName("outcome_note")] string? OutcomeNote,
    [property: JsonPropertyName("requested_utc")] DateTimeOffset RequestedUtc,
    [property: JsonPropertyName("updated_utc")] DateTimeOffset UpdatedUtc,
    [property: JsonPropertyName("verified_online_utc")] DateTimeOffset? VerifiedOnlineUtc);

public sealed record DevicePowerStatusDto(
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("last_contact_utc")] DateTimeOffset LastContactUtc,
    [property: JsonPropertyName("last_power_event_utc")] DateTimeOffset? LastPowerEventUtc,
    [property: JsonPropertyName("last_power_event_title")] string? LastPowerEventTitle,
    [property: JsonPropertyName("last_power_event_source")] string? LastPowerEventSource,
    [property: JsonPropertyName("last_wake_request")] AgentLinkWakeRecordDto? LastWakeRequest);

public sealed record RevokeApiKeyRequest(
    [property: JsonPropertyName("key_id")] string? KeyId,
    [property: JsonPropertyName("reason")] string? Reason);

public sealed record BackendAuditEntryDto(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("timestamp_utc")] DateTimeOffset TimestampUtc,
    [property: JsonPropertyName("method")] string Method,
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("key_id")] string KeyId,
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("status_code")] int StatusCode,
    [property: JsonPropertyName("outcome")] string Outcome,
    [property: JsonPropertyName("summary")] string Summary);

public sealed record HealthResponseDto(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("service")] string Service,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("timestamp_utc")] DateTimeOffset TimestampUtc);

public sealed record ApiErrorResponse(
    [property: JsonPropertyName("error")] string Error,
    [property: JsonPropertyName("message")] string Message);

public sealed record RemoteCommandEnqueueRequest(
    [property: JsonPropertyName("device_id")] string? DeviceId,
    [property: JsonPropertyName("tool_name")] string? ToolName,
    [property: JsonPropertyName("arguments")] System.Text.Json.JsonElement? Arguments,
    [property: JsonPropertyName("ttl_seconds")] int? TtlSeconds,
    [property: JsonPropertyName("whatsapp_confirmed")] bool? WhatsAppConfirmed,
    [property: JsonPropertyName("whatsapp_confirmation_ref")] string? WhatsAppConfirmationRef,
    [property: JsonPropertyName("reason")] string? Reason);

public sealed record RemoteCommandEnvelopeDto(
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
    [property: JsonPropertyName("expires_utc")] DateTimeOffset ExpiresUtc);

public sealed record RemoteCommandResultRequest(
    [property: JsonPropertyName("status")] string? Status,
    [property: JsonPropertyName("confirmation_tier")] string? ConfirmationTier,
    [property: JsonPropertyName("policy_decision")] string? PolicyDecision,
    [property: JsonPropertyName("whatsapp_summary")] string? WhatsAppSummary,
    [property: JsonPropertyName("dashboard_detail")] string? DashboardDetail,
    [property: JsonPropertyName("error_code")] string? ErrorCode,
    [property: JsonPropertyName("duration_ms")] long? DurationMs);

public sealed record RemoteCommandRecordDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("tool_name")] string ToolName,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("whatsapp_confirmed")] bool WhatsAppConfirmed,
    [property: JsonPropertyName("confirmation_tier")] string? ConfirmationTier,
    [property: JsonPropertyName("policy_decision")] string? PolicyDecision,
    [property: JsonPropertyName("whatsapp_summary")] string? WhatsAppSummary,
    [property: JsonPropertyName("dashboard_detail")] string? DashboardDetail,
    [property: JsonPropertyName("error_code")] string? ErrorCode,
    [property: JsonPropertyName("duration_ms")] long? DurationMs,
    [property: JsonPropertyName("created_utc")] DateTimeOffset CreatedUtc,
    [property: JsonPropertyName("expires_utc")] DateTimeOffset ExpiresUtc,
    [property: JsonPropertyName("dispatched_utc")] DateTimeOffset? DispatchedUtc,
    [property: JsonPropertyName("completed_utc")] DateTimeOffset? CompletedUtc);

public sealed record RemoteLongPollResponseDto(
    [property: JsonPropertyName("commands")] IReadOnlyList<RemoteCommandEnvelopeDto> Commands,
    [property: JsonPropertyName("replies")] IReadOnlyList<AgentLinkReplyDto> Replies,
    [property: JsonPropertyName("server_utc")] DateTimeOffset ServerUtc,
    [property: JsonPropertyName("has_more")] bool HasMore);

public sealed record RemoteChannelStatusDto(
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("connected")] bool Connected,
    [property: JsonPropertyName("active_pollers")] int ActivePollers,
    [property: JsonPropertyName("last_poll_utc")] DateTimeOffset? LastPollUtc,
    [property: JsonPropertyName("last_command_utc")] DateTimeOffset? LastCommandUtc,
    [property: JsonPropertyName("pending_commands")] int PendingCommands,
    [property: JsonPropertyName("recent_commands")] IReadOnlyList<RemoteCommandRecordDto> RecentCommands);

/// <summary>
/// Assembly marker type for WebApplicationFactory integration tests.
/// </summary>
public sealed class BackendApiEntryPoint;
