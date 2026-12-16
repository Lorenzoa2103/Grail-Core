using GeminiForWindows.Core.Config;
using GeminiForWindows.Core.Gemini;
using GeminiForWindows.Core.Storage;

namespace GeminiForWindows.Core.Chat;

public sealed record ChatTurnResult(
    ChatMessage UserMessage,
    ChatMessage? AssistantMessage,
    GeminiChatResult ApiResult);

/// <summary>
/// Coordinates Gemini API text chat, local SQLite conversation persistence, and non-sensitive API audit logging.
/// </summary>
public sealed class ChatService(
    GeminiApiKeyStore keyStore,
    GeminiClient geminiClient,
    SqliteChatStore store)
{
    private readonly GeminiApiKeyStore _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
    private readonly GeminiClient _geminiClient = geminiClient ?? throw new ArgumentNullException(nameof(geminiClient));
    private readonly SqliteChatStore _store = store ?? throw new ArgumentNullException(nameof(store));

    public ChatConversation EnsureActiveConversation() =>
        _store.GetLatestConversation() ?? _store.CreateConversation();

    public ChatConversation StartNewConversation(string? title = null) =>
        _store.CreateConversation(title);

    public IReadOnlyList<ChatMessage> GetMessages(string conversationId) =>
        _store.GetMessages(conversationId);

    public IReadOnlyList<ApiAuditEntry> GetRecentAuditEntries(int limit = 20) =>
        _store.GetRecentAuditEntries(limit);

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

        GeminiChatResult apiResult = await _geminiClient
            .SendChatMessageAsync(
                resolution.ApiKey,
                savedUserMessage.Content,
                model,
                conversation.LastInteractionId,
                cancellationToken)
            .ConfigureAwait(false);

        _store.AppendAuditEntry("chat", apiResult.Model, apiResult.IsSuccess, apiResult.HttpStatusCode, apiResult.ErrorKind);

        ChatMessage? savedAssistantMessage = null;
        if (apiResult.IsSuccess && !string.IsNullOrWhiteSpace(apiResult.ReplyText))
        {
            savedAssistantMessage = _store.AddMessage(conversation.Id, "model", apiResult.ReplyText, apiResult.Model);
            if (!string.IsNullOrWhiteSpace(apiResult.InteractionId))
            {
                _store.UpdateLastInteractionId(conversation.Id, apiResult.InteractionId);
            }
        }

        return new ChatTurnResult(savedUserMessage, savedAssistantMessage, apiResult);
    }
}
