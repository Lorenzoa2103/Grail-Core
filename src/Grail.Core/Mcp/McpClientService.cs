using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Grail.Core.Agent;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Tools;

namespace Grail.Core.Mcp;

/// <summary>
/// Manages local-only stdio MCP client connections configured and approved by the user.
/// Security invariants:
/// - Client is disabled by default; command allowlist is empty by default; all servers start disabled and unapproved.
/// - Shell interpreters are blocked unconditionally via <see cref="McpCommandGuard"/>.
/// - Discovered MCP tools enter the agent as typed <see cref="IAgentTool"/> wrappers with namespaced names
///   (<c>mcp__&lt;serverId&gt;__&lt;toolName&gt;</c>) and fail-closed risk classification (writes/unknowns require confirmation).
/// - Global kill switch (in-process and shared) immediately disconnects active transports and blocks calls.
/// - All outputs are sanitized/redacted; audit logs store strictly metadata.
/// </summary>
public sealed partial class McpClientService : IAsyncDisposable
{
    private static readonly JsonElement DefaultEmptySchema = ParseEmptySchema();

    private readonly McpClientConfigStore _configStore;
    private readonly KillSwitch _killSwitch;
    private readonly SharedKillSwitchState? _sharedKillSwitch;
    private readonly IAgentAuditSink? _auditSink;
    private readonly Func<McpCommandValidationResult, IMcpClientTransport> _transportFactory;
    private readonly ConcurrentDictionary<string, McpServerConnection> _connections = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, McpProxyAgentTool> _activeTools = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _lastErrors = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> _runtimeEnvironment =
        new(StringComparer.OrdinalIgnoreCase);
    private McpToolCallInterceptor? _toolCallInterceptor;
    private bool _disposed;

    public McpClientConfigStore ConfigStore => _configStore;

    public event EventHandler<string>? ConnectionStateChanged;

    public void SetToolCallInterceptor(McpToolCallInterceptor? interceptor) =>
        _toolCallInterceptor = interceptor;

    public bool IsServerConnected(string serverId) =>
        !string.IsNullOrWhiteSpace(serverId) &&
        !IsAnyKillSwitchEngaged() &&
        GetConfig().ClientEnabled &&
        _connections.TryGetValue(serverId, out McpServerConnection? conn) &&
        conn.Transport.IsConnected;

    public IReadOnlyList<McpDiscoveredTool> GetServerTools(string serverId)
    {
        if (string.IsNullOrWhiteSpace(serverId) || !IsServerConnected(serverId))
        {
            return [];
        }

        return _connections.TryGetValue(serverId, out McpServerConnection? conn)
            ? conn.Tools
            : [];
    }

    public bool TryGetServerTool(string serverId, string remoteToolName, out McpDiscoveredTool? descriptor)
    {
        descriptor = null;
        if (string.IsNullOrWhiteSpace(serverId) || string.IsNullOrWhiteSpace(remoteToolName))
        {
            return false;
        }

        IReadOnlyList<McpDiscoveredTool> tools = GetServerTools(serverId);
        descriptor = tools.FirstOrDefault(t => string.Equals(t.RemoteName, remoteToolName, StringComparison.OrdinalIgnoreCase));
        return descriptor is not null;
    }

    public Task<ToolExecutionResult> InvokeServerToolAsync(
        string serverId,
        string remoteToolName,
        JsonElement arguments,
        CancellationToken cancellationToken = default,
        bool bypassInterceptor = false,
        int maxOutputChars = ToolOutputSanitizer.DefaultMaxChars)
    {
        if (!TryGetServerTool(serverId, remoteToolName, out McpDiscoveredTool? descriptor) || descriptor is null)
        {
            return Task.FromResult(new ToolExecutionResult(
                false,
                string.Empty,
                $"Strumento MCP '{remoteToolName}' non disponibile sul server '{serverId}'."));
        }

        return InvokeToolAsync(descriptor, arguments, cancellationToken, bypassInterceptor, maxOutputChars);
    }

    public McpClientService(
        McpClientConfigStore configStore,
        KillSwitch killSwitch,
        SharedKillSwitchState? sharedKillSwitch = null,
        IAgentAuditSink? auditSink = null,
        Func<McpCommandValidationResult, IMcpClientTransport>? transportFactory = null)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
        _sharedKillSwitch = sharedKillSwitch;
        _auditSink = auditSink;
        _transportFactory = transportFactory ?? (v => new StdioMcpClientTransport(
            v.ResolvedCommand, v.Arguments, v.WorkingDirectory, v.SafeEnvironmentVariables));

        _killSwitch.StateChanged += OnKillSwitchStateChanged;
    }

    public McpClientConfig GetConfig() => _configStore.Load();

    /// <summary>
    /// Task 67: runtime-only environment for one server's child process
    /// (Playwright extension token). Kept in memory, applied at connect,
    /// never written to the MCP config file. Empty/null clears it.
    /// </summary>
    public void SetServerEnvironmentVariables(string serverId, IReadOnlyDictionary<string, string>? variables)
    {
        if (string.IsNullOrWhiteSpace(serverId)) return;
        if (variables is null || variables.Count == 0)
            _runtimeEnvironment.TryRemove(serverId, out _);
        else
            _runtimeEnvironment[serverId] = new Dictionary<string, string>(variables, StringComparer.Ordinal);
    }

    private IEnumerable<string?> RuntimeSecrets() =>
        _runtimeEnvironment.Values.SelectMany(v => v.Values).Cast<string?>();

    public McpClientConfig SaveConfig(McpClientConfig config)
    {
        McpClientConfig saved = _configStore.Save(config);
        _auditSink?.RecordAgentAudit("mcp", "mcp_config_save", "OK", saved.SafeServers.Count, 0,
            $"enabled={saved.ClientEnabled},allowlist={saved.SafeAllowedCommands.Count}");

        if (!saved.ClientEnabled)
        {
            _ = DisconnectAllAsync();
        }
        else
        {
            // Disconnect any server removed, disabled, or unapproved.
            var validIds = new HashSet<string>(
                saved.SafeServers.Where(s => s.IsEnabled && s.UserApproved).Select(s => s.Id),
                StringComparer.OrdinalIgnoreCase);
            foreach (string id in _connections.Keys.ToList())
            {
                if (!validIds.Contains(id))
                {
                    _ = DisconnectServerAsync(id);
                }
            }
        }

        return saved;
    }

    public McpClientConfig AddPreset(string presetId)
    {
        McpServerPreset? preset = McpPresetCatalog.All.FirstOrDefault(p => string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase));
        if (preset is null)
        {
            throw new ArgumentException("Preset MCP non trovato.", nameof(presetId));
        }

        McpClientConfig current = GetConfig();
        if (current.SafeServers.Any(s => string.Equals(s.Id, preset.Id, StringComparison.OrdinalIgnoreCase)))
        {
            return current;
        }

        var servers = new List<McpServerConfig>(current.SafeServers)
        {
            new(
                Id: preset.Id,
                DisplayName: preset.DisplayName,
                Command: preset.Command,
                Arguments: [.. preset.Arguments],
                WorkingDirectory: null,
                IsEnabled: false,
                UserApproved: false,
                DefaultRiskLevel: preset.RecommendedRiskLevel,
                Notes: preset.SetupNote)
        };

        // Never modifies AllowedCommands automatically and never enables/installs silently.
        return SaveConfig(current with { Servers = servers });
    }

    public IReadOnlyList<McpServerStatus> GetServerStatuses()
    {
        McpClientConfig config = GetConfig();
        var list = new List<McpServerStatus>(config.SafeServers.Count);
        foreach (McpServerConfig server in config.SafeServers)
        {
            bool connected = _connections.TryGetValue(server.Id, out McpServerConnection? conn) && conn.Transport.IsConnected;
            int toolCount = connected && conn is not null ? conn.Tools.Count : 0;
            _lastErrors.TryGetValue(server.Id, out string? lastErr);

            string label;
            string msg;
            if (!config.ClientEnabled)
            {
                label = "Client spento";
                msg = "Attiva il client MCP globale per collegarti.";
            }
            else if (connected)
            {
                label = "Connesso";
                msg = $"{toolCount} strumenti pronti nel registro.";
            }
            else if (!server.UserApproved)
            {
                label = "Da approvare";
                msg = "Approva comando e argomenti prima di attivarlo.";
            }
            else if (!server.IsEnabled)
            {
                label = "Disattivo";
                msg = "Attiva il server per connetterti.";
            }
            else if (!string.IsNullOrWhiteSpace(lastErr))
            {
                label = "Errore";
                msg = lastErr;
            }
            else
            {
                label = "Disconnesso";
                msg = "Premi Connetti per scoprire gli strumenti.";
            }

            list.Add(new McpServerStatus(server.Id, server.DisplayName, server.IsEnabled, server.UserApproved, connected, toolCount, label, msg));
        }

        return list;
    }

    public IReadOnlyList<ToolDefinition> GetActiveToolDefinitions()
    {
        if (IsAnyKillSwitchEngaged() || !GetConfig().ClientEnabled)
        {
            return [];
        }

        return _activeTools.Values
            .OrderBy(t => t.Definition.Name, StringComparer.Ordinal)
            .Select(t => t.Definition)
            .ToList();
    }

    public bool TryGetTool(string toolName, out IAgentTool? tool)
    {
        tool = null;
        if (string.IsNullOrWhiteSpace(toolName) || !toolName.StartsWith(McpClientDefaults.ToolNamePrefix, StringComparison.Ordinal))
        {
            return false;
        }

        if (IsAnyKillSwitchEngaged() || !GetConfig().ClientEnabled)
        {
            return false;
        }

        if (_activeTools.TryGetValue(toolName, out McpProxyAgentTool? proxy))
        {
            tool = proxy;
            return true;
        }

        return false;
    }

    public async Task<McpConnectResult> ConnectServerAsync(string serverId, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (IsAnyKillSwitchEngaged())
        {
            _auditSink?.RecordAgentAudit("mcp", "mcp_connect", "BlockedKillSwitch", 0, 0, $"server={SafeId(serverId)}");
            return new McpConnectResult(false, serverId, 0, "Bloccato dallo Stop emergenza.");
        }

        McpClientConfig config = GetConfig();
        if (!config.ClientEnabled)
        {
            _auditSink?.RecordAgentAudit("mcp", "mcp_connect", "BlockedDisabled", 0, 0, $"server={SafeId(serverId)}");
            return new McpConnectResult(false, serverId, 0, "Il client MCP globale è disattivato.");
        }

        McpServerConfig? server = config.SafeServers.FirstOrDefault(s => string.Equals(s.Id, serverId, StringComparison.OrdinalIgnoreCase));
        if (server is null)
        {
            return new McpConnectResult(false, serverId, 0, "Server MCP non trovato nella configurazione.");
        }

        if (!server.UserApproved || !server.IsEnabled)
        {
            _auditSink?.RecordAgentAudit("mcp", "mcp_connect", "BlockedUnapproved", 0, 0, $"server={server.Id}");
            return new McpConnectResult(false, server.Id, 0, "Server MCP non approvato o disattivato.");
        }

        McpCommandValidationResult validation = McpCommandGuard.Validate(server, config.SafeAllowedCommands);
        if (!validation.IsValid)
        {
            _lastErrors[server.Id] = validation.ErrorMessage!;
            _auditSink?.RecordAgentAudit("mcp", "mcp_connect", "BlockedCommand", 0, 0, $"server={server.Id}");
            return new McpConnectResult(false, server.Id, 0, validation.ErrorMessage!);
        }

        await DisconnectServerAsync(server.Id).ConfigureAwait(false);

        if (_runtimeEnvironment.TryGetValue(server.Id, out IReadOnlyDictionary<string, string>? runtimeEnv))
            validation = validation with { EnvironmentVariables = runtimeEnv };
        IMcpClientTransport transport = _transportFactory(validation);
        var conn = new McpServerConnection(server, transport);
        TimeSpan timeout = TimeSpan.FromSeconds(config.CallTimeoutSeconds);

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _killSwitch.Token);
            timeoutCts.CancelAfter(timeout);

            await transport.StartAsync(timeoutCts.Token).ConfigureAwait(false);

            // 1. initialize
            JsonElement initResp = await conn.SendRequestAsync(
                "initialize",
                new
                {
                    protocolVersion = McpClientDefaults.ProtocolVersion,
                    capabilities = new { },
                    clientInfo = new { name = AppInfo.Name, version = "1.0" }
                },
                timeoutCts.Token).ConfigureAwait(false);

            if (initResp.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException("Risposta initialize MCP non valida.");
            }

            // 2. notifications/initialized
            await conn.SendNotificationAsync("notifications/initialized", new { }, timeoutCts.Token).ConfigureAwait(false);

            // 3. tools/list
            JsonElement listResp = await conn.SendRequestAsync("tools/list", new { }, timeoutCts.Token).ConfigureAwait(false);
            List<McpDiscoveredTool> discovered = ParseToolsList(server, listResp);
            conn.SetTools(discovered);

            _connections[server.Id] = conn;
            RebuildActiveTools();
            _lastErrors.TryRemove(server.Id, out _);

            _auditSink?.RecordAgentAudit("mcp", "mcp_connect", "OK", discovered.Count, 0, $"server={server.Id},tools={discovered.Count}");
            ConnectionStateChanged?.Invoke(this, server.Id);
            return new McpConnectResult(true, server.Id, discovered.Count, $"Connesso: {discovered.Count} strumenti disponibili.");
        }
        catch (Exception ex)
        {
            await conn.DisposeAsync().ConfigureAwait(false);
            string safeMsg = SecretRedactor.RedactMultiple(ex.Message, RuntimeSecrets().ToArray());
            if (safeMsg.Length > 240) safeMsg = safeMsg[..240] + "…";
            _lastErrors[server.Id] = safeMsg;
            _auditSink?.RecordAgentAudit("mcp", "mcp_connect", "Failed", 0, 0, $"server={server.Id}");
            return new McpConnectResult(false, server.Id, 0, $"Connessione fallita: {safeMsg}");
        }
    }

    public async Task DisconnectServerAsync(string serverId)
    {
        if (_connections.TryRemove(serverId, out McpServerConnection? conn))
        {
            RebuildActiveTools();
            await conn.DisposeAsync().ConfigureAwait(false);
            _auditSink?.RecordAgentAudit("mcp", "mcp_disconnect", "OK", 0, 0, $"server={SafeId(serverId)}");
            ConnectionStateChanged?.Invoke(this, serverId);
        }
    }

    public async Task DisconnectAllAsync()
    {
        List<string> disconnectedIds = [];
        List<McpServerConnection> toDispose = [];
        foreach (string id in _connections.Keys.ToList())
        {
            if (_connections.TryRemove(id, out McpServerConnection? conn))
            {
                disconnectedIds.Add(id);
                toDispose.Add(conn);
            }
        }

        _activeTools.Clear();
        foreach (McpServerConnection conn in toDispose)
        {
            try { await conn.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        foreach (string id in disconnectedIds)
        {
            ConnectionStateChanged?.Invoke(this, id);
        }
    }

    internal async Task<ToolExecutionResult> InvokeToolAsync(
        McpDiscoveredTool descriptor,
        JsonElement arguments,
        CancellationToken cancellationToken,
        bool bypassInterceptor = false,
        int maxOutputChars = ToolOutputSanitizer.DefaultMaxChars)
    {
        if (IsAnyKillSwitchEngaged())
        {
            _auditSink?.RecordAgentAudit("mcp", "mcp_call", "BlockedKillSwitch", 0, 0, $"tool={descriptor.RegisteredName}");
            return new ToolExecutionResult(false, string.Empty, "Azione MCP bloccata dallo Stop emergenza.");
        }

        if (!bypassInterceptor && _toolCallInterceptor is not null)
        {
            ToolExecutionResult? intercepted = await _toolCallInterceptor(descriptor, arguments, cancellationToken).ConfigureAwait(false);
            if (intercepted is not null)
            {
                return intercepted;
            }
        }

        McpClientConfig config = GetConfig();
        if (!config.ClientEnabled)
        {
            _auditSink?.RecordAgentAudit("mcp", "mcp_call", "BlockedDisabled", 0, 0, $"tool={descriptor.RegisteredName}");
            return new ToolExecutionResult(false, string.Empty, "Client MCP disattivato.");
        }

        McpServerConfig? server = config.SafeServers.FirstOrDefault(s => string.Equals(s.Id, descriptor.ServerId, StringComparison.OrdinalIgnoreCase));
        if (server is null || !server.IsEnabled || !server.UserApproved)
        {
            _auditSink?.RecordAgentAudit("mcp", "mcp_call", "BlockedUnapproved", 0, 0, $"tool={descriptor.RegisteredName}");
            return new ToolExecutionResult(false, string.Empty, "Server MCP non attivo o non approvato.");
        }

        if (!_connections.TryGetValue(descriptor.ServerId, out McpServerConnection? conn) || !conn.Transport.IsConnected)
        {
            return new ToolExecutionResult(false, string.Empty, $"Server MCP '{descriptor.ServerId}' non connesso.");
        }

        object argsObj = arguments.ValueKind == JsonValueKind.Object ? arguments : DefaultEmptySchema;

        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _killSwitch.Token);
            linkedCts.CancelAfter(TimeSpan.FromSeconds(config.CallTimeoutSeconds));

            JsonElement result = await conn.SendRequestAsync(
                "tools/call",
                new
                {
                    name = descriptor.RemoteName,
                    arguments = argsObj
                },
                linkedCts.Token).ConfigureAwait(false);

            bool isError = result.ValueKind == JsonValueKind.Object
                && result.TryGetProperty("isError", out JsonElement errEl)
                && errEl.ValueKind == JsonValueKind.True;

            string text = ExtractToolCallText(result);
            // Il limite predefinito protegge il contesto del modello per gli
            // strumenti MCP generici. I chiamanti interni tipizzati possono
            // chiedere un limite più alto quando devono parsare l'output
            // prima di ridurlo a un riepilogo sicuro (snapshot Playwright).
            int boundedMaxOutputChars = Math.Clamp(maxOutputChars, 1, 1_000_000);
            SanitizedToolOutput sanitized = ToolOutputSanitizer.Sanitize(text, null, boundedMaxOutputChars);

            _auditSink?.RecordAgentAudit(
                "mcp",
                "mcp_call",
                isError ? "RemoteError" : "OK",
                1,
                0,
                $"tool={descriptor.RegisteredName},len={sanitized.OriginalLength},trunc={sanitized.WasTruncated}");

            return isError
                ? new ToolExecutionResult(false, string.Empty, sanitized.Text)
                : new ToolExecutionResult(true, sanitized.Text);
        }
        catch (OperationCanceledException) when (IsAnyKillSwitchEngaged())
        {
            _auditSink?.RecordAgentAudit("mcp", "mcp_call", "BlockedKillSwitch", 0, 0, $"tool={descriptor.RegisteredName}");
            return new ToolExecutionResult(false, string.Empty, "Azione MCP interrotta dallo Stop emergenza.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _auditSink?.RecordAgentAudit("mcp", "mcp_call", "Cancelled", 0, 0, $"tool={descriptor.RegisteredName}");
            throw;
        }
        catch (Exception ex)
        {
            _auditSink?.RecordAgentAudit("mcp", "mcp_call", "Failed", 0, 0, $"tool={descriptor.RegisteredName}");
            string safeErr = SecretRedactor.RedactMultiple(ex.Message, RuntimeSecrets().ToArray());
            return new ToolExecutionResult(false, string.Empty, $"Errore chiamata MCP: {safeErr}");
        }
    }

    private void RebuildActiveTools()
    {
        var next = new Dictionary<string, McpProxyAgentTool>(StringComparer.Ordinal);
        foreach (McpServerConnection conn in _connections.Values)
        {
            if (!conn.Transport.IsConnected) continue;
            foreach (McpDiscoveredTool tool in conn.Tools)
            {
                next[tool.RegisteredName] = new McpProxyAgentTool(this, tool);
            }
        }

        foreach (string key in _activeTools.Keys.ToList())
        {
            if (!next.ContainsKey(key))
            {
                _activeTools.TryRemove(key, out _);
            }
        }

        foreach (KeyValuePair<string, McpProxyAgentTool> kvp in next)
        {
            _activeTools[kvp.Key] = kvp.Value;
        }
    }

    private static List<McpDiscoveredTool> ParseToolsList(McpServerConfig server, JsonElement listResult)
    {
        var tools = new List<McpDiscoveredTool>();
        if (listResult.ValueKind != JsonValueKind.Object ||
            !listResult.TryGetProperty("tools", out JsonElement toolsEl) ||
            toolsEl.ValueKind != JsonValueKind.Array)
        {
            return tools;
        }

        string safeServerId = SanitizeToolToken(server.Id);
        foreach (JsonElement item in toolsEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            if (!item.TryGetProperty("name", out JsonElement nameEl) || nameEl.ValueKind != JsonValueKind.String) continue;

            string remoteName = (nameEl.GetString() ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(remoteName)) continue;

            string desc = item.TryGetProperty("description", out JsonElement descEl) && descEl.ValueKind == JsonValueKind.String
                ? (descEl.GetString() ?? string.Empty).Trim()
                : $"Strumento MCP {remoteName}.";

            bool readOnlyHint = false;
            bool destructiveHint = false;
            if (item.TryGetProperty("annotations", out JsonElement annEl) && annEl.ValueKind == JsonValueKind.Object)
            {
                if (annEl.TryGetProperty("readOnlyHint", out JsonElement roEl) && roEl.ValueKind == JsonValueKind.True)
                {
                    readOnlyHint = true;
                }

                if (annEl.TryGetProperty("destructiveHint", out JsonElement destEl) && destEl.ValueKind == JsonValueKind.True)
                {
                    destructiveHint = true;
                }
            }

            ToolRiskLevel risk = ClassifyRiskLevel(server.DefaultRiskLevel, readOnlyHint, destructiveHint);

            JsonElement schema = item.TryGetProperty("inputSchema", out JsonElement schemaEl) && schemaEl.ValueKind == JsonValueKind.Object
                ? schemaEl.Clone()
                : DefaultEmptySchema;

            string registeredName = $"{McpClientDefaults.ToolNamePrefix}{safeServerId}__{SanitizeToolToken(remoteName)}";
            if (registeredName.Length > 64)
            {
                registeredName = registeredName[..64].TrimEnd('_');
            }

            string taggedDesc = $"[MCP:{server.Id}] {desc}";
            tools.Add(new McpDiscoveredTool(server.Id, remoteName, registeredName, taggedDesc, risk, readOnlyHint, destructiveHint, schema));
        }

        return tools;
    }

    public static ToolRiskLevel ClassifyRiskLevel(ToolRiskLevel serverDefault, bool readOnlyHint, bool destructiveHint)
    {
        if (destructiveHint || serverDefault == ToolRiskLevel.DestructiveOrAdmin)
        {
            return ToolRiskLevel.DestructiveOrAdmin;
        }

        if (readOnlyHint && serverDefault == ToolRiskLevel.ReadOnly)
        {
            return ToolRiskLevel.ReadOnly;
        }

        // Fail-closed: unknown/write MCP tools always require confirmation via PolicyEngine.
        return ToolRiskLevel.ReversibleWrite;
    }

    private static string ExtractToolCallText(JsonElement result)
    {
        if (result.ValueKind == JsonValueKind.Object &&
            result.TryGetProperty("content", out JsonElement contentEl) &&
            contentEl.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (JsonElement part in contentEl.EnumerateArray())
            {
                if (part.ValueKind == JsonValueKind.Object &&
                    part.TryGetProperty("text", out JsonElement textEl) &&
                    textEl.ValueKind == JsonValueKind.String)
                {
                    if (sb.Length > 0) sb.AppendLine();
                    sb.Append(textEl.GetString());
                }
            }

            if (sb.Length > 0)
            {
                return sb.ToString();
            }
        }

        return result.ValueKind == JsonValueKind.Undefined ? "{}" : result.GetRawText();
    }

    private void OnKillSwitchStateChanged(object? sender, bool engaged)
    {
        if (engaged)
        {
            _ = DisconnectAllAsync();
        }
    }

    private bool IsAnyKillSwitchEngaged() =>
        _killSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() ?? false);

    private static string SanitizeToolToken(string raw)
    {
        string cleaned = InvalidToolTokenRegex().Replace(raw.Trim().ToLowerInvariant(), "_").Trim('_');
        return string.IsNullOrEmpty(cleaned) ? "tool" : cleaned;
    }

    private static string SafeId(string? id) =>
        string.IsNullOrWhiteSpace(id) ? "unknown" : SanitizeToolToken(id);

    private static JsonElement ParseEmptySchema()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"type":"object","properties":{}}""");
        return doc.RootElement.Clone();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _killSwitch.StateChanged -= OnKillSwitchStateChanged;
        await DisconnectAllAsync().ConfigureAwait(false);
    }

    [GeneratedRegex(@"[^a-z0-9_]+", RegexOptions.CultureInvariant)]
    private static partial Regex InvalidToolTokenRegex();

    private sealed class McpServerConnection(McpServerConfig server, IMcpClientTransport transport) : IAsyncDisposable
    {
        private readonly SemaphoreSlim _ioGate = new(1, 1);
        private int _nextId;

        public McpServerConfig Server { get; } = server;
        public IMcpClientTransport Transport { get; } = transport;
        public IReadOnlyList<McpDiscoveredTool> Tools { get; private set; } = [];

        public void SetTools(IReadOnlyList<McpDiscoveredTool> tools) => Tools = tools;

        public async Task SendNotificationAsync(string method, object @params, CancellationToken cancellationToken)
        {
            await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                string line = JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params });
                await Transport.SendLineAsync(line, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _ioGate.Release();
            }
        }

        public async Task<JsonElement> SendRequestAsync(string method, object @params, CancellationToken cancellationToken)
        {
            int id = Interlocked.Increment(ref _nextId);
            await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                string line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params });
                await Transport.SendLineAsync(line, cancellationToken).ConfigureAwait(false);

                while (true)
                {
                    string? rawResp = await Transport.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                    if (rawResp is null)
                    {
                        throw new InvalidOperationException($"Il server MCP '{Server.Id}' ha chiuso la connessione.");
                    }

                    if (string.IsNullOrWhiteSpace(rawResp))
                    {
                        continue;
                    }

                    using JsonDocument doc = JsonDocument.Parse(rawResp);
                    JsonElement root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    // Skip server-initiated notifications (no matching id).
                    if (!root.TryGetProperty("id", out JsonElement idEl) || idEl.ValueKind == JsonValueKind.Null)
                    {
                        continue;
                    }

                    if (idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt32(out int respId) && respId != id)
                    {
                        continue;
                    }

                    if (root.TryGetProperty("error", out JsonElement errEl) && errEl.ValueKind == JsonValueKind.Object)
                    {
                        string msg = errEl.TryGetProperty("message", out JsonElement msgEl) && msgEl.ValueKind == JsonValueKind.String
                            ? msgEl.GetString() ?? "Errore JSON-RPC MCP."
                            : "Errore JSON-RPC MCP.";
                        throw new InvalidOperationException(msg);
                    }

                    if (root.TryGetProperty("result", out JsonElement resEl))
                    {
                        return resEl.Clone();
                    }

                    return DefaultEmptySchema;
                }
            }
            finally
            {
                _ioGate.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Transport.DisposeAsync().ConfigureAwait(false);
            _ioGate.Dispose();
        }
    }
}

public delegate Task<ToolExecutionResult?> McpToolCallInterceptor(
    McpDiscoveredTool descriptor,
    JsonElement arguments,
    CancellationToken cancellationToken);

public sealed class McpProxyAgentTool : IAgentTool
{
    private readonly McpClientService _service;
    public McpDiscoveredTool Descriptor { get; }
    public ToolDefinition Definition { get; }

    public McpProxyAgentTool(McpClientService service, McpDiscoveredTool descriptor)
    {
        _service = service;
        Descriptor = descriptor;
        Definition = new ToolDefinition(
            Name: descriptor.RegisteredName,
            Description: descriptor.Description,
            RiskLevel: descriptor.RiskLevel,
            ParametersSchema: descriptor.InputSchema);
    }

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default) =>
        _service.InvokeToolAsync(Descriptor, arguments, cancellationToken);
}

