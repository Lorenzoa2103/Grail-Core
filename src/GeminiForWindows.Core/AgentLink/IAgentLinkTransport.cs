using GeminiForWindows.Core.Sync;

namespace GeminiForWindows.Core.AgentLink;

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
}
