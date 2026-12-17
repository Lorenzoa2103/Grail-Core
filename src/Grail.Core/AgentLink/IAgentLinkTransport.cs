using Grail.Core.Remote;
using Grail.Core.Sync;

namespace Grail.Core.AgentLink;

/// <summary>
/// Outbound-only transport abstraction toward the Task 12 ASP.NET Core backend.
/// Never opens listening sockets or inbound ports on the PC.
/// </summary>
public interface IAgentLinkTransport
{
    Task<AgentLinkOperationResult> UploadEncryptedReportAsync(
        string baseUrl,
        string apiKey,
        string deviceId,
        EncryptedReportEnvelope envelope,
        CancellationToken cancellationToken = default);

    Task<AgentLinkOperationResult> SendReportSummaryAsync(
        string baseUrl,
        string apiKey,
        AgentLinkReportSummaryPayload payload,
        CancellationToken cancellationToken = default);

    Task<AgentLinkOperationResult> SendMessageAsync(
        string baseUrl,
        string apiKey,
        AgentLinkMessagePayload payload,
        CancellationToken cancellationToken = default);

    Task<AgentLinkPollResult> PollRepliesAsync(
        string baseUrl,
        string apiKey,
        string deviceId,
        int limit,
        CancellationToken cancellationToken = default);

    Task<AgentLinkOperationResult> AcknowledgeReplyAsync(
        string baseUrl,
        string apiKey,
        string replyId,
        string outcome,
        CancellationToken cancellationToken = default);

    Task<AgentLinkOperationResult> RevokeApiKeyAsync(
        string baseUrl,
        string apiKey,
        string? keyId,
        string? reason,
        CancellationToken cancellationToken = default);

    async Task<AgentLinkLongPollResult> LongPollCommandsAsync(
        string baseUrl,
        string apiKey,
        string deviceId,
        int waitSeconds,
        int limit,
        CancellationToken cancellationToken = default)
    {
        AgentLinkPollResult legacy = await PollRepliesAsync(baseUrl, apiKey, deviceId, limit, cancellationToken)
            .ConfigureAwait(false);
        return new AgentLinkLongPollResult(
            legacy.IsSuccess,
            legacy.ErrorKind,
            legacy.Message,
            [],
            legacy.Replies,
            legacy.HttpStatusCode,
            legacy.RetryAfterSeconds);
    }

    Task<AgentLinkOperationResult> PostRemoteCommandResultAsync(
        string baseUrl,
        string apiKey,
        string commandId,
        RemoteCommandResultPayload payload,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new AgentLinkOperationResult(true, AgentLinkErrorKind.None, "OK"));

    Task<AgentLinkOperationResult> UploadPc2ScreenFrameAsync(
        string baseUrl,
        string apiKey,
        Pc2ScreenFrameUploadPayload payload,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new AgentLinkOperationResult(true, AgentLinkErrorKind.None, "OK"));

    Task<AgentLinkOperationResult> SendPc2TelemetryAsync(
        string baseUrl,
        string apiKey,
        Pc2TelemetryPayload payload,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new AgentLinkOperationResult(true, AgentLinkErrorKind.None, "OK"));
}
