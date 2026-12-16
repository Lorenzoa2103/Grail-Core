using System.Text.Json;
using Grail.Core.Config;
using Grail.Core.Gemini;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Storage;
using Grail.Core.Tools;

namespace Grail.Core.Chat;

public sealed record ChatTurnResult(
    ChatMessage UserMessage,
    ChatMessage? AssistantMessage,
    GeminiChatResult ApiResult);

/// <summary>
/// Coordinates Gemini API text chat, policy-checked function calling, global kill switch, SQLite persistence, and audit logging.
/// </summary>
public sealed class ChatService(
    GeminiApiKeyStore keyStore,
    GeminiClient geminiClient,
    SqliteChatStore store,
    ToolRegistry? toolRegistry = null,
    int maxToolRounds = 4,
    PolicyEngine? policyEngine = null)
{
    private readonly GeminiApiKeyStore _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
    private readonly GeminiClient _geminiClient = geminiClient ?? throw new ArgumentNullException(nameof(geminiClient));
    private readonly SqliteChatStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly ToolRegistry? _toolRegistry = toolRegistry;
    private readonly PolicyEngine _policyEngine = policyEngine ?? new PolicyEngine(new KillSwitch());
    private readonly int _maxToolRounds = maxToolRounds > 0
        ? maxToolRounds
        : throw new ArgumentOutOfRangeException(nameof(maxToolRounds), "maxToolRounds deve essere positivo.");

    public KillSwitch KillSwitch => _policyEngine.KillSwitch;

    public ChatConversation EnsureActiveConversation() =>
        _store.GetLatestConversation() ?? _store.CreateConversation();

    public ChatConversation StartNewConversation(string? title = null) =>
        _store.CreateConversation(title);

    public IReadOnlyList<ChatConversation> GetConversations(int limit = 50) =>
        _store.GetConversations(limit);

    public ChatConversation? GetConversation(string conversationId) =>
        _store.GetConversation(conversationId);

    public IReadOnlyList<ChatMessage> GetMessages(string conversationId) =>
        _store.GetMessages(conversationId);

    public IReadOnlyList<ApiAuditEntry> GetRecentAuditEntries(int limit = 20) =>
        _store.GetRecentAuditEntries(limit);

    public IReadOnlyList<ToolAuditEntry> GetRecentToolAuditEntries(int limit = 20) =>
        _store.GetRecentToolAuditEntries(limit);

    public IReadOnlyList<PolicyAuditEntry> GetRecentPolicyAuditEntries(int limit = 20) =>
        _store.GetRecentPolicyAuditEntries(limit);

    public bool EngageKillSwitch()
    {
        bool changed = _policyEngine.KillSwitch.Engage();
        if (changed)
        {
            _store.AppendPolicyAuditEntry(
                conversationId: null,
                toolName: "global_kill_switch",
                riskLevel: ToolRiskLevel.DestructiveOrAdmin,
                decision: "KillSwitchEngaged",
                reasonCode: "UserOrHotkeyTriggered");
        }

        return changed;
    }

    public bool ResetKillSwitch()
    {
        bool changed = _policyEngine.KillSwitch.Reset();
        if (changed)
        {
            _store.AppendPolicyAuditEntry(
                conversationId: null,
                toolName: "global_kill_switch",
                riskLevel: ToolRiskLevel.DestructiveOrAdmin,
                decision: "KillSwitchReset",
                reasonCode: "UserReset");
        }

        return changed;
    }

    public void RecordPolicyEvent(string toolName, ToolRiskLevel riskLevel, string decision, string reasonCode) =>
        _store.AppendPolicyAuditEntry(
            conversationId: null,
            toolName: toolName,
            riskLevel: riskLevel,
            decision: decision,
            reasonCode: reasonCode);

    public async Task<GeminiConnectionResult> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        string model = _keyStore.ResolveModel();
        if (_policyEngine.KillSwitch.IsEngaged)
        {
            _store.AppendPolicyAuditEntry(null, "connection_test", ToolRiskLevel.ReadOnly, nameof(PolicyDecision.DeniedKillSwitch), "KillSwitchActive");
            return new GeminiConnectionResult(false, model, "Operazione bloccata dal kill switch globale.", GeminiConnectionErrorKind.ApiError);
        }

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

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _policyEngine.KillSwitch.Token);
        try
        {
            GeminiConnectionResult result = await _geminiClient
                .TestConnectionAsync(resolution.ApiKey, model, linkedCts.Token)
                .ConfigureAwait(false);

            _store.AppendAuditEntry("connection_test", result.Model, result.IsSuccess, result.HttpStatusCode, result.ErrorKind);
            return result;
        }
        catch (OperationCanceledException) when (_policyEngine.KillSwitch.IsEngaged && !cancellationToken.IsCancellationRequested)
        {
            _store.AppendPolicyAuditEntry(null, "connection_test", ToolRiskLevel.ReadOnly, nameof(PolicyDecision.DeniedKillSwitch), "KillSwitchCancelledInFlight");
            return new GeminiConnectionResult(false, model, "Test connessione interrotto dal kill switch globale.", GeminiConnectionErrorKind.ApiError);
        }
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
        if (string.Equals(conversation.Title, "Nuova chat", StringComparison.OrdinalIgnoreCase))
        {
            string autoTitle = BuildConversationTitle(savedUserMessage.Content);
            if (!string.IsNullOrWhiteSpace(autoTitle))
            {
                _store.UpdateConversationTitle(conversation.Id, autoTitle);
            }
        }

        string model = _keyStore.ResolveModel();

        if (_policyEngine.KillSwitch.IsEngaged)
        {
            _store.AppendPolicyAuditEntry(
                conversation.Id,
                "chat_turn",
                ToolRiskLevel.ReadOnly,
                nameof(PolicyDecision.DeniedKillSwitch),
                "KillSwitchActive");
            var blocked = new GeminiChatResult(
                false,
                model,
                "Kill switch globale attivo: agente fermo. Ripristina l'agente per continuare.",
                GeminiConnectionErrorKind.ApiError);
            return new ChatTurnResult(savedUserMessage, null, blocked);
        }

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

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _policyEngine.KillSwitch.Token);
        IReadOnlyList<ToolDefinition>? tools = _toolRegistry?.Definitions;
        GeminiChatResult apiResult;
        try
        {
            apiResult = await _geminiClient
                .SendChatMessageAsync(
                    resolution.ApiKey,
                    savedUserMessage.Content,
                    model,
                    conversation.LastInteractionId,
                    tools,
                    linkedCts.Token)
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
                    linkedCts.Token).ConfigureAwait(false);

                apiResult = await _geminiClient
                    .SendToolResultsAsync(
                        resolution.ApiKey,
                        toolResults,
                        apiResult.InteractionId,
                        model,
                        tools,
                        linkedCts.Token)
                    .ConfigureAwait(false);

                _store.AppendAuditEntry("chat_tool_followup", apiResult.Model, apiResult.IsSuccess, apiResult.HttpStatusCode, apiResult.ErrorKind);
                rounds++;
            }
        }
        catch (OperationCanceledException) when (_policyEngine.KillSwitch.IsEngaged && !cancellationToken.IsCancellationRequested)
        {
            _store.AppendPolicyAuditEntry(
                conversation.Id,
                "chat_turn",
                ToolRiskLevel.ReadOnly,
                nameof(PolicyDecision.DeniedKillSwitch),
                "KillSwitchCancelledInFlight");
            apiResult = new GeminiChatResult(
                false,
                model,
                "Operazione interrotta immediatamente dal kill switch globale.",
                GeminiConnectionErrorKind.ApiError);
            return new ChatTurnResult(savedUserMessage, null, apiResult);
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
            IAgentTool? tool = null;
            _toolRegistry?.TryGetTool(call.Name, out tool);

            PolicyEvaluation evaluation = await _policyEngine
                .EvaluateAsync(call.Name, tool, call.Arguments, activeApiKey, cancellationToken)
                .ConfigureAwait(false);

            _store.AppendPolicyAuditEntry(
                conversationId,
                call.Name,
                evaluation.RiskLevel,
                evaluation.Decision.ToString(),
                evaluation.ReasonCode);

            if (!evaluation.IsPermitted || tool is null)
            {
                if (evaluation.Decision == PolicyDecision.DeniedToolNotAllowed)
                {
                    _store.AppendToolAuditEntry(
                        conversationId,
                        call.Name,
                        ToolRiskLevel.DestructiveOrAdmin,
                        isSuccess: false,
                        wasTruncated: false,
                        outputLength: 0,
                        summary: "ToolNotAllowed");
                }

                string refusalJson = JsonSerializer.Serialize(new { error = evaluation.UserFacingMessage });
                results.Add(new GeminiFunctionResult(call.CallId, call.Name, refusalJson));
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

    private static string BuildConversationTitle(string message)
    {
        string singleLine = string.Join(
            ' ',
            message.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (singleLine.Length <= 48)
        {
            return singleLine;
        }

        return singleLine[..47].TrimEnd() + "…";
    }
}
