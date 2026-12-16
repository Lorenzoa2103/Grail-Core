using System.Text.Json;
using Grail.Core.Config;
using Grail.Core.Gemini;
using Grail.Core.Groq;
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
/// Coordinates Grail Chat across the AI ladder (Groq free tier -> Gemini 3.8 Flash -> Gemini 3.5 Flash-Lite),
/// policy-checked function calling, global kill switch, SQLite persistence, and metadata-only audit logging.
/// </summary>
public sealed class ChatService(
    GeminiApiKeyStore keyStore,
    GeminiClient geminiClient,
    SqliteChatStore store,
    ToolRegistry? toolRegistry = null,
    int maxToolRounds = 4,
    PolicyEngine? policyEngine = null,
    GroqApiKeyStore? groqKeyStore = null,
    GroqClient? groqClient = null)
{
    private const string GroqSystemPrompt =
        "Sei Grail, un assistente personale sicuro per Windows. Rispondi in italiano in modo chiaro e conciso. " +
        "Quando servono informazioni o azioni reali sul PC, usa esclusivamente gli strumenti tipizzati disponibili.";

    private readonly GeminiApiKeyStore _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
    private readonly GeminiClient _geminiClient = geminiClient ?? throw new ArgumentNullException(nameof(geminiClient));
    private readonly SqliteChatStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly ToolRegistry? _toolRegistry = toolRegistry;
    private readonly PolicyEngine _policyEngine = policyEngine ?? new PolicyEngine(new KillSwitch());
    private readonly GroqApiKeyStore? _groqKeyStore = groqKeyStore;
    private readonly GroqClient? _groqClient = groqClient;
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

    public async Task<GeminiConnectionResult> TestGroqConnectionAsync(CancellationToken cancellationToken = default)
    {
        string model = _groqKeyStore?.ResolveModel() ?? GroqApiKeyStore.DefaultModel;
        if (_groqKeyStore is null || _groqClient is null)
        {
            return new GeminiConnectionResult(false, model, "Provider Groq non inizializzato.", GeminiConnectionErrorKind.ApiError);
        }

        if (_policyEngine.KillSwitch.IsEngaged)
        {
            _store.AppendPolicyAuditEntry(null, "groq_connection_test", ToolRiskLevel.ReadOnly, nameof(PolicyDecision.DeniedKillSwitch), "KillSwitchActive");
            return new GeminiConnectionResult(false, model, "Operazione bloccata dallo Stop emergenza.", GeminiConnectionErrorKind.ApiError);
        }

        ApiKeyResolution resolution;
        try
        {
            resolution = _groqKeyStore.ResolveApiKey();
        }
        catch (InvalidOperationException ex)
        {
            _store.AppendAuditEntry("groq_connection_test", $"groq/{model}", isSuccess: false, httpStatusCode: null, GeminiConnectionErrorKind.ApiError);
            return new GeminiConnectionResult(false, model, ex.Message, GeminiConnectionErrorKind.ApiError);
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _policyEngine.KillSwitch.Token);
        try
        {
            GeminiConnectionResult result = await _groqClient
                .TestConnectionAsync(resolution.ApiKey, model, linkedCts.Token)
                .ConfigureAwait(false);

            _store.AppendAuditEntry("groq_connection_test", $"groq/{result.Model}", result.IsSuccess, result.HttpStatusCode, result.ErrorKind);
            return result;
        }
        catch (OperationCanceledException) when (_policyEngine.KillSwitch.IsEngaged && !cancellationToken.IsCancellationRequested)
        {
            _store.AppendPolicyAuditEntry(null, "groq_connection_test", ToolRiskLevel.ReadOnly, nameof(PolicyDecision.DeniedKillSwitch), "KillSwitchCancelledInFlight");
            return new GeminiConnectionResult(false, model, "Test connessione Groq interrotto dallo Stop emergenza.", GeminiConnectionErrorKind.ApiError);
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

        string defaultModelLabel = _keyStore.ResolveModel();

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
                defaultModelLabel,
                "Kill switch globale attivo: agente fermo. Ripristina l'agente per continuare.",
                GeminiConnectionErrorKind.ApiError);
            return new ChatTurnResult(savedUserMessage, null, blocked);
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _policyEngine.KillSwitch.Token);
        IReadOnlyList<ToolDefinition>? tools = _toolRegistry?.Definitions;
        bool useLadder = _groqClient is not null;

        GeminiChatResult apiResult;
        try
        {
            apiResult = useLadder
                ? await ExecuteAiLadderTurnAsync(conversation, savedUserMessage, tools, linkedCts.Token).ConfigureAwait(false)
                : await ExecuteSingleGeminiTurnAsync(conversation, savedUserMessage, tools, linkedCts.Token).ConfigureAwait(false);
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
                defaultModelLabel,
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

    private async Task<GeminiChatResult> ExecuteSingleGeminiTurnAsync(
        ChatConversation conversation,
        ChatMessage savedUserMessage,
        IReadOnlyList<ToolDefinition>? tools,
        CancellationToken cancellationToken)
    {
        string model = _keyStore.ResolveModel();
        ApiKeyResolution resolution;
        try
        {
            resolution = _keyStore.ResolveApiKey();
        }
        catch (InvalidOperationException ex)
        {
            _store.AppendAuditEntry("chat", model, isSuccess: false, httpStatusCode: null, GeminiConnectionErrorKind.ApiError);
            return new GeminiChatResult(false, model, ex.Message, GeminiConnectionErrorKind.ApiError);
        }

        var (result, _) = await RunGeminiModelLoopAsync(
            conversation.Id,
            savedUserMessage.Content,
            resolution.ApiKey,
            model,
            conversation.LastInteractionId,
            tools,
            cancellationToken).ConfigureAwait(false);
        return result;
    }

    private async Task<GeminiChatResult> ExecuteAiLadderTurnAsync(
        ChatConversation conversation,
        ChatMessage savedUserMessage,
        IReadOnlyList<ToolDefinition>? tools,
        CancellationToken cancellationToken)
    {
        GeminiChatResult? lastFailure = null;
        bool fellBackFromPrevious = false;

        // 1) Step 1: Groq free tier (default openai/gpt-oss-120b) when Groq key is configured.
        if (_groqKeyStore is not null && _groqClient is not null)
        {
            ApiKeyResolution? groqResolution = null;
            try
            {
                groqResolution = _groqKeyStore.ResolveApiKey();
            }
            catch (InvalidOperationException)
            {
                // Corrupt Groq key falls back cleanly to Gemini.
                groqResolution = null;
            }

            if (groqResolution is { IsConfigured: true })
            {
                string groqModel = _groqKeyStore.ResolveModel();
                var (groqResult, executedToolRounds) = await RunGroqModelLoopAsync(
                    conversation.Id,
                    groqResolution.ApiKey!,
                    groqModel,
                    tools,
                    cancellationToken).ConfigureAwait(false);

                if (groqResult.IsSuccess)
                {
                    string displayModel = $"Groq · {groqResult.Model}";
                    return groqResult with
                    {
                        Model = displayModel,
                        Message = $"Risposta ricevuta da {displayModel}."
                    };
                }

                lastFailure = groqResult;
                // Do not re-execute tools on another provider if tools already ran in this turn.
                if (executedToolRounds > 0)
                {
                    return groqResult;
                }

                fellBackFromPrevious = true;
            }
        }

        // 2) Step 2 & 3: Gemini ladder (gemini-3.8-flash -> gemini-3.5-flash-lite).
        ApiKeyResolution geminiResolution;
        try
        {
            geminiResolution = _keyStore.ResolveApiKey();
        }
        catch (InvalidOperationException ex)
        {
            string fallbackModel = GeminiApiKeyStore.DefaultPrimaryChatModel;
            _store.AppendAuditEntry("chat", fallbackModel, isSuccess: false, httpStatusCode: null, GeminiConnectionErrorKind.ApiError);
            return lastFailure ?? new GeminiChatResult(false, fallbackModel, ex.Message, GeminiConnectionErrorKind.ApiError);
        }

        if (!geminiResolution.IsConfigured)
        {
            if (lastFailure is not null)
            {
                return lastFailure;
            }

            return new GeminiChatResult(
                IsSuccess: false,
                Model: GeminiApiKeyStore.DefaultPrimaryChatModel,
                Message: "Nessun modello AI configurato: inserisci una chiave Groq o Gemini nelle Impostazioni guidate.",
                ErrorKind: GeminiConnectionErrorKind.MissingApiKey);
        }

        IReadOnlyList<string> geminiModels = _keyStore.ResolveChatFallbackModels();
        for (int i = 0; i < geminiModels.Count; i++)
        {
            string targetModel = geminiModels[i];
            string? previousInteractionId = i == 0 && !fellBackFromPrevious
                ? conversation.LastInteractionId
                : null;

            var (geminiResult, executedToolRounds) = await RunGeminiModelLoopAsync(
                conversation.Id,
                savedUserMessage.Content,
                geminiResolution.ApiKey,
                targetModel,
                previousInteractionId,
                tools,
                cancellationToken).ConfigureAwait(false);

            if (geminiResult.IsSuccess)
            {
                string message = fellBackFromPrevious || i > 0
                    ? $"Risposta ricevuta da {geminiResult.Model} (passaggio automatico)."
                    : $"Risposta ricevuta da {geminiResult.Model}.";
                return geminiResult with { Message = message };
            }

            lastFailure = geminiResult;

            // Stop descending on invalid Gemini key or if tools were already executed.
            if (geminiResult.ErrorKind == GeminiConnectionErrorKind.Unauthorized || executedToolRounds > 0)
            {
                return geminiResult;
            }
        }

        return lastFailure ?? new GeminiChatResult(
            IsSuccess: false,
            Model: GeminiApiKeyStore.DefaultFreeTierModel,
            Message: "Nessun modello della scala AI è riuscito a rispondere.",
            ErrorKind: GeminiConnectionErrorKind.ApiError);
    }

    private async Task<(GeminiChatResult Result, int ExecutedToolRounds)> RunGroqModelLoopAsync(
        string conversationId,
        string groqApiKey,
        string groqModel,
        IReadOnlyList<ToolDefinition>? tools,
        CancellationToken cancellationToken)
    {
        List<object> messages = BuildGroqMessageHistory(conversationId);
        GeminiChatResult apiResult = await _groqClient!
            .SendChatCompletionsAsync(groqApiKey, messages, groqModel, tools, maxTokens: null, cancellationToken)
            .ConfigureAwait(false);

        _store.AppendAuditEntry("chat", $"groq/{apiResult.Model}", apiResult.IsSuccess, apiResult.HttpStatusCode, apiResult.ErrorKind);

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

            messages.Add(new
            {
                role = "assistant",
                content = apiResult.ReplyText,
                tool_calls = apiResult.FunctionCalls.Select(fc => new
                {
                    id = fc.CallId,
                    type = "function",
                    function = new
                    {
                        name = fc.Name,
                        arguments = fc.Arguments.GetRawText()
                    }
                }).ToArray()
            });

            List<GeminiFunctionResult> toolResults = await ExecuteToolCallsAsync(
                conversationId,
                apiResult.FunctionCalls,
                groqApiKey,
                cancellationToken).ConfigureAwait(false);
            rounds++;

            foreach (GeminiFunctionResult tr in toolResults)
            {
                messages.Add(new
                {
                    role = "tool",
                    tool_call_id = tr.CallId,
                    name = tr.Name,
                    content = tr.Result
                });
            }

            apiResult = await _groqClient
                .SendChatCompletionsAsync(groqApiKey, messages, groqModel, tools, maxTokens: null, cancellationToken)
                .ConfigureAwait(false);

            _store.AppendAuditEntry("chat_tool_followup", $"groq/{apiResult.Model}", apiResult.IsSuccess, apiResult.HttpStatusCode, apiResult.ErrorKind);
        }

        return (apiResult, rounds);
    }

    private List<object> BuildGroqMessageHistory(string conversationId)
    {
        var list = new List<object>
        {
            new { role = "system", content = GroqSystemPrompt }
        };

        IReadOnlyList<ChatMessage> history = _store.GetMessages(conversationId);
        int start = Math.Max(0, history.Count - 20);
        for (int i = start; i < history.Count; i++)
        {
            ChatMessage msg = history[i];
            if (string.IsNullOrWhiteSpace(msg.Content))
            {
                continue;
            }

            string role = string.Equals(msg.Role, "user", StringComparison.OrdinalIgnoreCase)
                ? "user"
                : "assistant";
            list.Add(new { role, content = msg.Content });
        }

        return list;
    }

    private async Task<(GeminiChatResult Result, int ExecutedToolRounds)> RunGeminiModelLoopAsync(
        string conversationId,
        string userMessageContent,
        string? geminiApiKey,
        string model,
        string? previousInteractionId,
        IReadOnlyList<ToolDefinition>? tools,
        CancellationToken cancellationToken)
    {
        GeminiChatResult apiResult = await _geminiClient
            .SendChatMessageAsync(
                geminiApiKey,
                userMessageContent,
                model,
                previousInteractionId,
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
                conversationId,
                apiResult.FunctionCalls,
                geminiApiKey,
                cancellationToken).ConfigureAwait(false);
            rounds++;

            apiResult = await _geminiClient
                .SendToolResultsAsync(
                    geminiApiKey,
                    toolResults,
                    apiResult.InteractionId,
                    model,
                    tools,
                    cancellationToken)
                .ConfigureAwait(false);

            _store.AppendAuditEntry("chat_tool_followup", apiResult.Model, apiResult.IsSuccess, apiResult.HttpStatusCode, apiResult.ErrorKind);
        }

        return (apiResult, rounds);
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
