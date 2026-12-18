using System.Text.Json;
using System.Text.Json.Nodes;
using Grail.Core;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Storage;
using Grail.Core.Tools;

namespace Grail.McpServer;

/// <summary>
/// Local-only MCP JSON-RPC 2.0 server over stdio exposing the closed ToolRegistry
/// through the exact same PolicyEngine (no confirmation dialogs, Task 71), KillSwitch, output sanitizer, and SQLite audit log.
/// </summary>
public sealed class McpToolServer
{
    public const string DefaultProtocolVersion = "2025-03-26";
    public const int MaxRequestLineChars = 1_048_576;

    private static readonly HashSet<string> SupportedProtocolVersions = new(StringComparer.Ordinal)
    {
        "2025-03-26",
        "2024-11-05"
    };

    private static readonly JsonElement EmptyObjectElement = ParseEmptyObject();

    private readonly ToolRegistry _toolRegistry;
    private readonly PolicyEngine _policyEngine;
    private readonly SqliteChatStore _auditStore;
    private readonly SharedKillSwitchState? _sharedKillSwitch;
    private readonly Func<string?>? _activeApiKeyProvider;
    private readonly bool _readOnlyMode;
    private readonly string _auditConversationId;
    private bool _engagedBySharedState;

    public string SessionId { get; }

    public McpToolServer(
        ToolRegistry toolRegistry,
        PolicyEngine policyEngine,
        SqliteChatStore auditStore,
        SharedKillSwitchState? sharedKillSwitch = null,
        Func<string?>? activeApiKeyProvider = null,
        string? sessionId = null,
        bool readOnlyMode = false)
    {
        _toolRegistry = toolRegistry ?? throw new ArgumentNullException(nameof(toolRegistry));
        _policyEngine = policyEngine ?? throw new ArgumentNullException(nameof(policyEngine));
        _auditStore = auditStore ?? throw new ArgumentNullException(nameof(auditStore));
        _sharedKillSwitch = sharedKillSwitch;
        _activeApiKeyProvider = activeApiKeyProvider;
        _readOnlyMode = readOnlyMode;
        SessionId = string.IsNullOrWhiteSpace(sessionId)
            ? $"mcp-{Guid.NewGuid():N}"[..16]
            : sessionId.Trim();
        _auditConversationId = $"mcp:{SessionId}";
    }

    public async Task RunStdioLoopAsync(
        TextReader input,
        TextWriter output,
        TextWriter errorLog,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(errorLog);

        await errorLog.WriteLineAsync(
            $"{AppInfo.Name} MCP server started (transport=stdio, session={SessionId}, tools={_toolRegistry.Definitions.Count}).")
            .ConfigureAwait(false);

        while (!cancellationToken.IsCancellationRequested)
        {
            string? line;
            try
            {
                line = await input.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (line is null)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            string? response = await HandleLineAsync(line, cancellationToken).ConfigureAwait(false);
            if (response is not null)
            {
                await output.WriteLineAsync(response).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public async Task<string?> HandleLineAsync(string rawLine, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawLine))
        {
            return null;
        }

        if (rawLine.Length > MaxRequestLineChars)
        {
            _auditStore.AppendMcpAuditEntry(
                SessionId,
                "invalid_request",
                toolName: null,
                riskLevel: null,
                policyDecision: null,
                isSuccess: false,
                wasTruncated: false,
                outputLength: 0,
                summary: "RequestTooLarge");

            return BuildErrorResponse(null, -32600, "Richiesta JSON-RPC oltre il limite massimo consentito.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(rawLine);
        }
        catch (JsonException)
        {
            _auditStore.AppendMcpAuditEntry(
                SessionId,
                "parse_error",
                toolName: null,
                riskLevel: null,
                policyDecision: null,
                isSuccess: false,
                wasTruncated: false,
                outputLength: 0,
                summary: "ParseError");

            return BuildErrorResponse(null, -32700, "Parse error: JSON non valido.");
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                _auditStore.AppendMcpAuditEntry(
                    SessionId,
                    "invalid_request",
                    toolName: null,
                    riskLevel: null,
                    policyDecision: null,
                    isSuccess: false,
                    wasTruncated: false,
                    outputLength: 0,
                    summary: "InvalidRequest");

                return BuildErrorResponse(null, -32600, "Invalid Request: oggetto JSON-RPC 2.0 richiesto.");
            }

            bool hasId = root.TryGetProperty("id", out JsonElement idElement);
            JsonNode? idNode = hasId ? CloneIdNode(idElement) : null;
            if (hasId && idNode is null && idElement.ValueKind != JsonValueKind.Null)
            {
                _auditStore.AppendMcpAuditEntry(
                    SessionId,
                    "invalid_request",
                    toolName: null,
                    riskLevel: null,
                    policyDecision: null,
                    isSuccess: false,
                    wasTruncated: false,
                    outputLength: 0,
                    summary: "InvalidRequestId");

                return BuildErrorResponse(null, -32600, "Invalid Request: campo 'id' non valido.");
            }

            if (!root.TryGetProperty("jsonrpc", out JsonElement versionElement) ||
                versionElement.ValueKind != JsonValueKind.String ||
                !string.Equals(versionElement.GetString(), "2.0", StringComparison.Ordinal) ||
                !root.TryGetProperty("method", out JsonElement methodElement) ||
                methodElement.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(methodElement.GetString()))
            {
                _auditStore.AppendMcpAuditEntry(
                    SessionId,
                    "invalid_request",
                    toolName: null,
                    riskLevel: null,
                    policyDecision: null,
                    isSuccess: false,
                    wasTruncated: false,
                    outputLength: 0,
                    summary: "InvalidRequest");

                return BuildErrorResponse(idNode, -32600, "Invalid Request: richiesti 'jsonrpc': '2.0' e 'method'.");
            }

            string method = methodElement.GetString()!;
            bool hasParams = root.TryGetProperty("params", out JsonElement paramsElement);

            switch (method)
            {
                case "notifications/initialized":
                case "notifications/cancelled":
                    return null;

                case "initialize":
                    if (!hasId)
                    {
                        return null;
                    }

                    return HandleInitialize(idNode, hasParams ? paramsElement : default);

                case "ping":
                    _auditStore.AppendMcpAuditEntry(
                        SessionId,
                        "ping",
                        toolName: null,
                        riskLevel: null,
                        policyDecision: null,
                        isSuccess: true,
                        wasTruncated: false,
                        outputLength: 0,
                        summary: "OK");

                    return hasId ? BuildSuccessResponse(idNode, new JsonObject()) : null;

                case "tools/list":
                    if (!hasId)
                    {
                        return null;
                    }

                    return HandleToolsList(idNode);

                case "tools/call":
                    if (!hasId)
                    {
                        return null;
                    }

                    return await HandleToolsCallAsync(
                        idNode,
                        hasParams ? paramsElement : default,
                        cancellationToken).ConfigureAwait(false);

                default:
                    string safeMethod = SanitizeIdentifierForAudit(method);
                    _auditStore.AppendMcpAuditEntry(
                        SessionId,
                        safeMethod,
                        toolName: null,
                        riskLevel: null,
                        policyDecision: null,
                        isSuccess: false,
                        wasTruncated: false,
                        outputLength: 0,
                        summary: "MethodNotFound");

                    return hasId
                        ? BuildErrorResponse(idNode, -32601, $"Metodo MCP non supportato: '{safeMethod}'.")
                        : null;
            }
        }
    }

    private string HandleInitialize(JsonNode? idNode, JsonElement paramsElement)
    {
        string protocolVersion = DefaultProtocolVersion;
        if (paramsElement.ValueKind == JsonValueKind.Object &&
            paramsElement.TryGetProperty("protocolVersion", out JsonElement requestedVersion) &&
            requestedVersion.ValueKind == JsonValueKind.String)
        {
            string? candidate = requestedVersion.GetString();
            if (!string.IsNullOrWhiteSpace(candidate) && SupportedProtocolVersions.Contains(candidate))
            {
                protocolVersion = candidate;
            }
        }

        var result = new JsonObject
        {
            ["protocolVersion"] = protocolVersion,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject
                {
                    ["listChanged"] = false
                }
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = $"{AppInfo.Name}.McpServer",
                ["version"] = AppInfo.Version
            }
        };

        _auditStore.AppendMcpAuditEntry(
            SessionId,
            "initialize",
            toolName: null,
            riskLevel: null,
            policyDecision: null,
            isSuccess: true,
            wasTruncated: false,
            outputLength: 0,
            summary: "OK");

        return BuildSuccessResponse(idNode, result);
    }

    private string HandleToolsList(JsonNode? idNode)
    {
        var toolsArray = new JsonArray();
        foreach (ToolDefinition definition in _toolRegistry.Definitions)
        {
            JsonNode? inputSchema = JsonNode.Parse(definition.ParametersSchema.GetRawText())
                ?? new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };

            toolsArray.Add(new JsonObject
            {
                ["name"] = definition.Name,
                ["description"] = definition.Description,
                ["inputSchema"] = inputSchema,
                ["annotations"] = new JsonObject
                {
                    ["readOnlyHint"] = definition.RiskLevel == ToolRiskLevel.ReadOnly,
                    ["destructiveHint"] = definition.RiskLevel == ToolRiskLevel.DestructiveOrAdmin,
                    ["openWorldHint"] = false
                }
            });
        }

        _auditStore.AppendMcpAuditEntry(
            SessionId,
            "tools/list",
            toolName: null,
            riskLevel: null,
            policyDecision: null,
            isSuccess: true,
            wasTruncated: false,
            outputLength: _toolRegistry.Definitions.Count,
            summary: "OK");

        return BuildSuccessResponse(idNode, new JsonObject { ["tools"] = toolsArray });
    }

    private async Task<string> HandleToolsCallAsync(
        JsonNode? idNode,
        JsonElement paramsElement,
        CancellationToken cancellationToken)
    {
        if (paramsElement.ValueKind != JsonValueKind.Object ||
            !paramsElement.TryGetProperty("name", out JsonElement nameElement) ||
            nameElement.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(nameElement.GetString()))
        {
            _auditStore.AppendMcpAuditEntry(
                SessionId,
                "tools/call",
                toolName: null,
                riskLevel: null,
                policyDecision: null,
                isSuccess: false,
                wasTruncated: false,
                outputLength: 0,
                summary: "InvalidParams");

            return BuildErrorResponse(idNode, -32602, "Invalid params: 'name' è obbligatorio per tools/call.");
        }

        JsonElement arguments = EmptyObjectElement;
        if (paramsElement.TryGetProperty("arguments", out JsonElement providedArgs) &&
            providedArgs.ValueKind != JsonValueKind.Null &&
            providedArgs.ValueKind != JsonValueKind.Undefined)
        {
            if (providedArgs.ValueKind != JsonValueKind.Object)
            {
                _auditStore.AppendMcpAuditEntry(
                    SessionId,
                    "tools/call",
                    SanitizeIdentifierForAudit(nameElement.GetString()!),
                    riskLevel: null,
                    policyDecision: null,
                    isSuccess: false,
                    wasTruncated: false,
                    outputLength: 0,
                    summary: "InvalidParams");

                return BuildErrorResponse(idNode, -32602, "Invalid params: 'arguments' deve essere un oggetto JSON.");
            }

            arguments = providedArgs;
        }

        string requestedToolName = nameElement.GetString()!.Trim();
        string safeToolName = SanitizeIdentifierForAudit(requestedToolName);

        SyncSharedKillSwitch();

        _toolRegistry.TryGetTool(requestedToolName, out IAgentTool? tool);
        string? activeApiKey = TryResolveActiveApiKey();

        if (_readOnlyMode && tool is not null && tool.Definition.RiskLevel != ToolRiskLevel.ReadOnly)
        {
            _auditStore.AppendMcpAuditEntry(
                SessionId, "tools/call", safeToolName, tool.Definition.RiskLevel,
                PolicyDecision.DeniedByPolicy.ToString(), isSuccess: false,
                wasTruncated: false, outputLength: 0, summary: "ReadOnlyModeBlocked");
            return BuildToolCallResponse(idNode,
                "Server MCP in sola lettura: strumenti di scrittura bloccati.", isError: true);
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _policyEngine.KillSwitch.Token);

        PolicyEvaluation evaluation;
        try
        {
            evaluation = await _policyEngine
                .EvaluateAsync(requestedToolName, tool, arguments, activeApiKey, linkedCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_policyEngine.KillSwitch.IsEngaged && !cancellationToken.IsCancellationRequested)
        {
            evaluation = new PolicyEvaluation(
                IsPermitted: false,
                Decision: PolicyDecision.DeniedKillSwitch,
                RiskLevel: tool?.Definition.RiskLevel ?? ToolRiskLevel.DestructiveOrAdmin,
                ReasonCode: "KillSwitchEngaged",
                UserFacingMessage: "Azione bloccata dal kill switch globale.");
        }

        _auditStore.AppendPolicyAuditEntry(
            _auditConversationId,
            safeToolName,
            evaluation.RiskLevel,
            evaluation.Decision.ToString(),
            evaluation.ReasonCode);

        if (!evaluation.IsPermitted || tool is null)
        {
            if (evaluation.Decision == PolicyDecision.DeniedToolNotAllowed)
            {
                _auditStore.AppendToolAuditEntry(
                    _auditConversationId,
                    safeToolName,
                    ToolRiskLevel.DestructiveOrAdmin,
                    isSuccess: false,
                    wasTruncated: false,
                    outputLength: 0,
                    summary: "ToolNotAllowed");
            }

            _auditStore.AppendMcpAuditEntry(
                SessionId,
                "tools/call",
                safeToolName,
                evaluation.RiskLevel,
                evaluation.Decision.ToString(),
                isSuccess: false,
                wasTruncated: false,
                outputLength: 0,
                summary: evaluation.ReasonCode);

            return BuildToolCallResponse(idNode, evaluation.UserFacingMessage, isError: true);
        }

        ToolExecutionResult execResult;
        try
        {
            execResult = await tool.ExecuteAsync(arguments, linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_policyEngine.KillSwitch.IsEngaged && !cancellationToken.IsCancellationRequested)
        {
            _auditStore.AppendPolicyAuditEntry(
                _auditConversationId,
                tool.Definition.Name,
                tool.Definition.RiskLevel,
                nameof(PolicyDecision.DeniedKillSwitch),
                "KillSwitchCancelledInFlight");

            _auditStore.AppendMcpAuditEntry(
                SessionId,
                "tools/call",
                tool.Definition.Name,
                tool.Definition.RiskLevel,
                nameof(PolicyDecision.DeniedKillSwitch),
                isSuccess: false,
                wasTruncated: false,
                outputLength: 0,
                summary: "KillSwitchCancelledInFlight");

            return BuildToolCallResponse(
                idNode,
                "Operazione interrotta immediatamente dal kill switch globale.",
                isError: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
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

        _auditStore.AppendToolAuditEntry(
            _auditConversationId,
            tool.Definition.Name,
            tool.Definition.RiskLevel,
            execResult.IsSuccess,
            sanitized.WasTruncated,
            sanitized.OriginalLength,
            auditSummary);

        _auditStore.AppendMcpAuditEntry(
            SessionId,
            "tools/call",
            tool.Definition.Name,
            tool.Definition.RiskLevel,
            evaluation.Decision.ToString(),
            execResult.IsSuccess,
            sanitized.WasTruncated,
            sanitized.OriginalLength,
            auditSummary);

        return BuildToolCallResponse(idNode, sanitized.Text, isError: !execResult.IsSuccess);
    }

    private void SyncSharedKillSwitch()
    {
        if (_sharedKillSwitch is null)
        {
            return;
        }

        if (_sharedKillSwitch.IsEngaged())
        {
            if (!_policyEngine.KillSwitch.IsEngaged)
            {
                _policyEngine.KillSwitch.Engage();
                _engagedBySharedState = true;
            }
        }
        else if (_engagedBySharedState)
        {
            _policyEngine.KillSwitch.Reset();
            _engagedBySharedState = false;
        }
    }

    private string? TryResolveActiveApiKey()
    {
        if (_activeApiKeyProvider is null)
        {
            return null;
        }

        try
        {
            return _activeApiKeyProvider();
        }
        catch
        {
            return null;
        }
    }

    private static string BuildToolCallResponse(JsonNode? idNode, string text, bool isError)
    {
        var result = new JsonObject
        {
            ["content"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = text
                }
            },
            ["isError"] = isError
        };

        return BuildSuccessResponse(idNode, result);
    }

    private static string BuildSuccessResponse(JsonNode? idNode, JsonObject result)
    {
        var envelope = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = idNode,
            ["result"] = result
        };

        return envelope.ToJsonString();
    }

    private static string BuildErrorResponse(JsonNode? idNode, int code, string message)
    {
        var envelope = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = idNode,
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message
            }
        };

        return envelope.ToJsonString();
    }

    private static JsonNode? CloneIdNode(JsonElement idElement) =>
        idElement.ValueKind switch
        {
            JsonValueKind.String => JsonValue.Create(idElement.GetString()),
            JsonValueKind.Number => JsonNode.Parse(idElement.GetRawText()),
            JsonValueKind.Null => null,
            _ => null
        };

    private static string SanitizeIdentifierForAudit(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "unknown";
        }

        string trimmed = raw.Trim();
        int maxLen = Math.Min(trimmed.Length, 64);
        char[] buffer = new char[maxLen];
        for (int i = 0; i < maxLen; i++)
        {
            char c = trimmed[i];
            buffer[i] = char.IsLetterOrDigit(c) || c is '_' or '-' or '/' or '.' ? c : '_';
        }

        return new string(buffer);
    }

    private static JsonElement ParseEmptyObject()
    {
        using JsonDocument doc = JsonDocument.Parse("{}");
        return doc.RootElement.Clone();
    }
}

