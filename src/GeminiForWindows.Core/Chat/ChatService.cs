using System.Text.Json;
using GeminiForWindows.Core.Config;
using GeminiForWindows.Core.Gemini;
using GeminiForWindows.Core.Security;
using GeminiForWindows.Core.Storage;
using GeminiForWindows.Core.Tools;

namespace GeminiForWindows.Core.Chat;

public sealed record ChatTurnResult(
    ChatMessage UserMessage,
    ChatMessage? AssistantMessage,
    GeminiChatResult ApiResult);

/// <summary>
/// Coordinates Gemini API text chat, bounded function calling over typed tools, local SQLite persistence, and audit logging.
/// </summary>
public sealed class ChatService(
    GeminiApiKeyStore keyStore,
    GeminiClient geminiClient,
    SqliteChatStore store,
    ToolRegistry? toolRegistry = null,
    int maxToolRounds = 4)
{
    private readonly GeminiApiKeyStore _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
    private readonly GeminiClient _geminiClient = geminiClient ?? throw new ArgumentNullException(nameof(geminiClient));
    private readonly SqliteChatStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly ToolRegistry? _toolRegistry = toolRegistry;
    private readonly int _maxToolRounds = maxToolRounds > 0
        ? maxToolRounds
        : throw new ArgumentOutOfRangeException(nameof(maxToolRounds), "maxToolRounds deve essere positivo.");

    public ChatConversation EnsureActiveConversation() =>
        _store.GetLatestConversation() ?? _store.CreateConversation();

    public ChatConversation StartNewConversation(string? title = null) =>
        _store.CreateConversation(title);

    public IReadOnlyList<ChatMessage> GetMessages(string conversationId) =>
        _store.GetMessages(conversationId);

    public IReadOnlyList<ApiAuditEntry> GetRecentAuditEntries(int limit = 20) =>
        _store.GetRecentAuditEntries(limit);

    public IReadOnlyList<ToolAuditEntry> GetRecentToolAuditEntries(int limit = 20) =>
        _store.GetRecentToolAuditEntries(limit);

    public async Task<GeminiConnectionResult> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        string model = _keyStore.ResolveModel();
        ApiKeyResolution resolution;
        try
        {
            resolution = _keyStore.ResolveApiKey();
        }
        catch (InvalidOperationException ex)
        {
            _store.AppendAuditEntry("connection_test", model, isSuccess: false, httpStatusCode: null, GeminiConnectionErrorKind.ApiError);
            return new GeminiConnectionResult(false, model, ex.Message, GeminiConnectionErrorKind.ApiError);
        }

        GeminiConnectionResult result = await _geminiClient
            .TestConnectionAsync(resolution.ApiKey, model, cancellationToken)
            .ConfigureAwait(false);

        _store.AppendAuditEntry("connection_test", result.Model, result.IsSuccess, result.HttpStatusCode, result.ErrorKind);
        return result;
    }

    public async Task<ChatTurnResult> SendMessageAsync(
        string conversationId,
        string userMessage,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(conversationId))
        {
            throw new ArgumentException("Conversation ID obbligatorio.", nameof(conversationId));
        }

        if (string.IsNullOrWhiteSpace(userMessage))
        {
            throw new ArgumentException("Il messaggio utente non può essere vuoto.", nameof(userMessage));
        }

        ChatConversation conversation = _store.GetConversation(conversationId)
            ?? throw new InvalidOperationException("Conversazione non trovata nello storico locale.");

        ChatMessage savedUserMessage = _store.AddMessage(conversation.Id, "user", userMessage);
        string model = _keyStore.ResolveModel();

        ApiKeyResolution resolution;
        try
        {
            resolution = _keyStore.ResolveApiKey();
        }
        catch (InvalidOperationException ex)
        {
            _store.AppendAuditEntry("chat", model, isSuccess: false, httpStatusCode: null, GeminiConnectionErrorKind.ApiError);
            var dpapiError = new GeminiChatResult(false, model, ex.Message, GeminiConnectionErrorKind.ApiError);
            return new ChatTurnResult(savedUserMessage, null, dpapiError);
        }

        IReadOnlyList<ToolDefinition>? tools = _toolRegistry?.Definitions;
        GeminiChatResult apiResult = await _geminiClient
            .SendChatMessageAsync(
                resolution.ApiKey,
                savedUserMessage.Content,
                model,
                conversation.LastInteractionId,
                tools,
                cancellationToken)
            .ConfigureAwait(false);

        _store.AppendAuditEntry("chat", apiResult.Model, apiResult.IsSuccess, apiResult.HttpStatusCode, apiResult.ErrorKind);

        int rounds = 0;
        while (apiResult.IsSuccess && apiResult.FunctionCalls is { Count: > 0 })
        {
            if (rounds >= _maxToolRounds)
            {
                apiResult = new GeminiChatResult(
                    IsSuccess: false,
                    Model: apiResult.Model,
                    Message: $"Limite massimo di chiamate agli strumenti ({_maxToolRounds}) raggiunto per questo turno.",
                    ErrorKind: GeminiConnectionErrorKind.ApiError,
                    HttpStatusCode: apiResult.HttpStatusCode);
                break;
            }

            if (string.IsNullOrWhiteSpace(apiResult.InteractionId))
            {
                apiResult = new GeminiChatResult(
                    IsSuccess: false,
                    Model: apiResult.Model,
                    Message: "Risposta Gemini incompleta: Interaction ID mancante per proseguire il tool calling.",
                    ErrorKind: GeminiConnectionErrorKind.ApiError,
                    HttpStatusCode: apiResult.HttpStatusCode);
                break;
            }

            List<GeminiFunctionResult> toolResults = await ExecuteToolCallsAsync(
                conversation.Id,
                apiResult.FunctionCalls,
                resolution.ApiKey,
                cancellationToken).ConfigureAwait(false);

            apiResult = await _geminiClient
                .SendToolResultsAsync(
                    resolution.ApiKey,
                    toolResults,
                    apiResult.InteractionId,
                    model,
                    tools,
                    cancellationToken)
                .ConfigureAwait(false);

            _store.AppendAuditEntry("chat_tool_followup", apiResult.Model, apiResult.IsSuccess, apiResult.HttpStatusCode, apiResult.ErrorKind);
            rounds++;
        }

        ChatMessage? savedAssistantMessage = null;
        if (apiResult.IsSuccess)
        {
            if (!string.IsNullOrWhiteSpace(apiResult.InteractionId))
            {
                _store.UpdateLastInteractionId(conversation.Id, apiResult.InteractionId);
            }

            if (!string.IsNullOrWhiteSpace(apiResult.ReplyText))
            {
                savedAssistantMessage = _store.AddMessage(conversation.Id, "model", apiResult.ReplyText, apiResult.Model);
            }
        }

        return new ChatTurnResult(savedUserMessage, savedAssistantMessage, apiResult);
    }

    private async Task<List<GeminiFunctionResult>> ExecuteToolCallsAsync(
        string conversationId,
        IReadOnlyList<GeminiFunctionCall> calls,
        string? activeApiKey,
        CancellationToken cancellationToken)
    {
        var results = new List<GeminiFunctionResult>(calls.Count);
        foreach (GeminiFunctionCall call in calls)
        {
            if (_toolRegistry is null || !_toolRegistry.TryGetTool(call.Name, out IAgentTool? tool) || tool is null)
            {
                _store.AppendToolAuditEntry(
                    conversationId,
                    call.Name,
                    ToolRiskLevel.DestructiveOrAdmin,
                    isSuccess: false,
                    wasTruncated: false,
                    outputLength: 0,
                    summary: "ToolNotAllowed");
                results.Add(new GeminiFunctionResult(call.CallId, call.Name, """{"error":"Strumento non consentito."}"""));
                continue;
            }

            ToolExecutionResult execResult;
            try
            {
                execResult = await tool.ExecuteAsync(call.Arguments, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                execResult = new ToolExecutionResult(false, string.Empty, ex.Message);
            }

            string rawPayload = execResult.IsSuccess
                ? execResult.Output
                : JsonSerializer.Serialize(new { error = execResult.ErrorMessage ?? "Errore esecuzione strumento." });

            SanitizedToolOutput sanitized = ToolOutputSanitizer.Sanitize(rawPayload, activeApiKey);
            string auditSummary = execResult.IsSuccess
                ? (sanitized.WasTruncated ? "OK (Truncated)" : "OK")
                : "ExecutionError";

            _store.AppendToolAuditEntry(
                conversationId,
                tool.Definition.Name,
                tool.Definition.RiskLevel,
                execResult.IsSuccess,
                sanitized.WasTruncated,
                sanitized.OriginalLength,
                auditSummary);

            results.Add(new GeminiFunctionResult(call.CallId, call.Name, sanitized.Text));
        }

        return results;
    }
}
