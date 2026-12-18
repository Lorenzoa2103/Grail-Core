using System.Text.Json;
using Grail.Core.Config;
using Grail.Core.Gemini;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Storage;
using Grail.Core.Tools;

namespace Grail.Core.Voice;

/// <summary>
/// Manages an opt-in Gemini Live API voice session with explicit microphone activation,
/// global kill switch cutoff, metadata-only SQLite audit, and PolicyEngine-checked tool execution.
/// </summary>
public sealed class VoiceSessionService : IAsyncDisposable
{
    private readonly GeminiApiKeyStore _keyStore;
    private readonly SqliteChatStore _store;
    private readonly PolicyEngine _policyEngine;
    private readonly ToolRegistry? _toolRegistry;
    private readonly Func<IGeminiLiveTransport> _transportFactory;
    private readonly IAudioInputDevice _audioInput;
    private readonly IAudioOutputDevice _audioOutput;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly SemaphoreSlim _sendGate = new(1, 1);

    private IGeminiLiveTransport? _transport;
    private CancellationTokenSource? _sessionCts;
    private Task? _receiveLoopTask;
    private string? _activeSessionId;
    private string? _activeApiKey;
    private int _audioChunksSent;
    private int _audioChunksReceived;
    private int _toolCallsCount;
    private int _auditFinalized;
    private bool _disposed;
    private readonly object _audioSendChainGate = new();
    private Task _audioSendChain = Task.CompletedTask;

    public VoiceSessionState State { get; private set; } = VoiceSessionState.Idle;
    public bool IsMicrophoneActive => _audioInput.IsCapturing && State == VoiceSessionState.Listening;

    public event EventHandler<VoiceStateSnapshot>? StateChanged;

    public VoiceSessionService(
        GeminiApiKeyStore keyStore,
        SqliteChatStore store,
        PolicyEngine policyEngine,
        ToolRegistry? toolRegistry,
        IAudioInputDevice audioInput,
        IAudioOutputDevice audioOutput,
        Func<IGeminiLiveTransport>? transportFactory = null)
    {
        _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _policyEngine = policyEngine ?? throw new ArgumentNullException(nameof(policyEngine));
        _toolRegistry = toolRegistry;
        _audioInput = audioInput ?? throw new ArgumentNullException(nameof(audioInput));
        _audioOutput = audioOutput ?? throw new ArgumentNullException(nameof(audioOutput));
        _transportFactory = transportFactory ?? (() => new ClientWebSocketLiveTransport());

        // Microphone is NEVER started automatically; chunk forwarding is wired only when StartSessionAsync runs.
        _audioInput.AudioChunkAvailable += OnAudioChunkAvailable;
        _policyEngine.KillSwitch.StateChanged += OnKillSwitchStateChanged;
    }

    public async Task<VoiceSessionStartResult> StartSessionAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string model = _keyStore.ResolveLiveModel();

            if (State is VoiceSessionState.Connecting or VoiceSessionState.Listening)
            {
                return new VoiceSessionStartResult(true, _activeSessionId, model, "Sessione vocale già attiva.");
            }

            if (_transport is not null || _sessionCts is not null)
            {
                await CleanupSessionResourcesAsync("ServerClosed").ConfigureAwait(false);
            }

            if (_policyEngine.KillSwitch.IsEngaged)
            {
                _store.AppendPolicyAuditEntry(
                    conversationId: null,
                    toolName: "voice_session",
                    riskLevel: ToolRiskLevel.ReversibleWrite,
                    decision: nameof(PolicyDecision.DeniedKillSwitch),
                    reasonCode: "KillSwitchActive");

                UpdateState(VoiceSessionState.Stopped, "Voce bloccata: kill switch globale attivo.");
                return new VoiceSessionStartResult(false, null, model, "Kill switch globale attivo: impossibile avviare la sessione vocale.");
            }

            ApiKeyResolution resolution;
            try
            {
                resolution = _keyStore.ResolveApiKey();
            }
            catch (InvalidOperationException ex)
            {
                UpdateState(VoiceSessionState.Error, ex.Message);
                return new VoiceSessionStartResult(false, null, model, ex.Message);
            }

            if (!resolution.IsConfigured || string.IsNullOrWhiteSpace(resolution.ApiKey))
            {
                string msg = $"Chiave Gemini API non configurata. Imposta {GeminiApiKeyStore.ApiKeyEnvVar} o salva la chiave in DPAPI.";
                UpdateState(VoiceSessionState.Error, msg);
                return new VoiceSessionStartResult(false, null, model, msg);
            }

            string sessionId = Guid.NewGuid().ToString("N");
            _activeSessionId = sessionId;
            _activeApiKey = resolution.ApiKey;
            _audioChunksSent = 0;
            _audioChunksReceived = 0;
            _toolCallsCount = 0;
            _auditFinalized = 0;

            _store.StartVoiceSessionAudit(sessionId, model);
            UpdateState(VoiceSessionState.Connecting, $"Connessione a Gemini Live ({model})...");

            var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _policyEngine.KillSwitch.Token);
            _sessionCts = sessionCts;

            IGeminiLiveTransport transport = _transportFactory();
            _transport = transport;

            try
            {
                await transport.ConnectAsync(GeminiLiveProtocol.LiveEndpoint, resolution.ApiKey, sessionCts.Token).ConfigureAwait(false);

                string setupJson = GeminiLiveProtocol.BuildSetupMessage(model, _toolRegistry?.Definitions);
                await SendTransportMessageAsync(transport, setupJson, sessionCts.Token).ConfigureAwait(false);

                // Wait for setupComplete before activating the microphone.
                bool setupAcked = false;
                while (!setupAcked)
                {
                    string? raw = await transport.ReceiveTextAsync(sessionCts.Token).ConfigureAwait(false);
                    if (raw is null)
                    {
                        throw new InvalidOperationException("Connessione Gemini Live chiusa prima del completamento setup.");
                    }

                    LiveServerMessage msg = GeminiLiveProtocol.ParseServerMessage(raw);
                    if (msg.IsSetupComplete)
                    {
                        setupAcked = true;
                    }
                }

                if (_policyEngine.KillSwitch.IsEngaged || sessionCts.IsCancellationRequested)
                {
                    throw new OperationCanceledException("Kill switch attivo prima dell'avvio microfono.");
                }

                _audioInput.Start();
                UpdateState(VoiceSessionState.Listening, $"Microfono attivo — sessione vocale avviata ({model}).");

                _receiveLoopTask = Task.Run(() => RunReceiveLoopAsync(sessionId, transport, sessionCts.Token));
                return new VoiceSessionStartResult(true, sessionId, model, $"Sessione vocale attiva ({model}).");
            }
            catch (OperationCanceledException)
            {
                string reason = _policyEngine.KillSwitch.IsEngaged ? "KillSwitch" : "UserCancelled";
                await CleanupSessionResourcesAsync(reason).ConfigureAwait(false);
                string message = _policyEngine.KillSwitch.IsEngaged
                    ? "Sessione vocale interrotta dal kill switch globale."
                    : "Avvio sessione vocale annullato.";
                UpdateState(VoiceSessionState.Stopped, message);
                return new VoiceSessionStartResult(false, sessionId, model, message);
            }
            catch (Exception ex)
            {
                string safeError = SecretRedactor.Redact(ex.Message, resolution.ApiKey);
                await CleanupSessionResourcesAsync("ConnectionError").ConfigureAwait(false);
                string message = $"Errore connessione Gemini Live: {safeError}";
                UpdateState(VoiceSessionState.Error, message);
                return new VoiceSessionStartResult(false, sessionId, model, message);
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task StopSessionAsync(string reason = "UserStopped")
    {
        if (_disposed)
        {
            return;
        }

        // Stop hardware capture and playback immediately without waiting for lock/network.
        SafeStopAudioHardware();

        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_activeSessionId is null && _transport is null)
            {
                if (State != VoiceSessionState.Idle)
                {
                    UpdateState(VoiceSessionState.Stopped, "Microfono spento.");
                }

                return;
            }

            await CleanupSessionResourcesAsync(reason).ConfigureAwait(false);
            string msg = string.Equals(reason, "KillSwitch", StringComparison.Ordinal)
                ? "Sessione vocale interrotta dal kill switch globale. Microfono spento."
                : "Sessione vocale terminata. Microfono spento.";
            UpdateState(VoiceSessionState.Stopped, msg);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private void OnKillSwitchStateChanged(object? sender, bool isEngaged)
    {
        if (!isEngaged)
        {
            return;
        }

        // Immediate hardware cutoff before async teardown.
        SafeStopAudioHardware();
        try
        {
            _sessionCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed.
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await StopSessionAsync("KillSwitch").ConfigureAwait(false);
            }
            catch
            {
                // Never crash background kill-switch cleanup.
            }
        });
    }

    private void OnAudioChunkAvailable(object? sender, ReadOnlyMemory<byte> chunk)
    {
        if (chunk.IsEmpty || State != VoiceSessionState.Listening || _policyEngine.KillSwitch.IsEngaged)
        {
            return;
        }

        IGeminiLiveTransport? transport = _transport;
        CancellationTokenSource? cts = _sessionCts;
        if (transport is null || cts is null || cts.IsCancellationRequested)
        {
            return;
        }

        string json = GeminiLiveProtocol.BuildAudioChunkMessage(chunk.Span);
        // Catena ordinata: i chunk PCM devono partire nell'ordine di cattura.
        lock (_audioSendChainGate)
        {
            _audioSendChain = _audioSendChain.ContinueWith(async _ =>
            {
                try
                {
                    await SendTransportMessageAsync(transport, json, cts.Token).ConfigureAwait(false);
                    Interlocked.Increment(ref _audioChunksSent);
                }
                catch
                {
                    // Send errors are handled by the receive/lifecycle path.
                }
            }, TaskScheduler.Default).Unwrap();
        }
    }

    private async Task RunReceiveLoopAsync(
        string sessionId,
        IGeminiLiveTransport transport,
        CancellationToken cancellationToken)
    {
        string endReason = "ServerClosed";
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                string? raw = await transport.ReceiveTextAsync(cancellationToken).ConfigureAwait(false);
                if (raw is null)
                {
                    break;
                }

                LiveServerMessage message;
                try
                {
                    message = GeminiLiveProtocol.ParseServerMessage(raw);
                }
                catch (JsonException)
                {
                    continue;
                }

                if (message.IsInterrupted)
                {
                    _audioOutput.Clear();
                }

                foreach (byte[] audioChunk in message.AudioChunks)
                {
                    if (cancellationToken.IsCancellationRequested || _policyEngine.KillSwitch.IsEngaged)
                    {
                        break;
                    }

                    Interlocked.Increment(ref _audioChunksReceived);
                    _audioOutput.EnqueuePcm(audioChunk);
                }

                if (message.ToolCalls.Count > 0)
                {
                    List<GeminiFunctionResult> results = await ExecuteVoiceToolCallsAsync(
                        sessionId,
                        message.ToolCalls,
                        cancellationToken).ConfigureAwait(false);

                    if (!cancellationToken.IsCancellationRequested && !_policyEngine.KillSwitch.IsEngaged)
                    {
                        string toolRespJson = GeminiLiveProtocol.BuildToolResponseMessage(results);
                        await SendTransportMessageAsync(transport, toolRespJson, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            endReason = _policyEngine.KillSwitch.IsEngaged ? "KillSwitch" : "UserStopped";
        }
        catch
        {
            endReason = _policyEngine.KillSwitch.IsEngaged ? "KillSwitch" : "ConnectionError";
        }
        finally
        {
            if (_policyEngine.KillSwitch.IsEngaged)
            {
                endReason = "KillSwitch";
            }

            SafeStopAudioHardware();
            FinalizeAuditOnce(sessionId, endReason);
            if (State == VoiceSessionState.Listening)
            {
                string status = endReason switch
                {
                    "KillSwitch" => "Sessione vocale interrotta dal kill switch globale. Microfono spento.",
                    "ConnectionError" => "Sessione vocale interrotta per errore di connessione. Microfono spento.",
                    _ => "Sessione vocale terminata. Microfono spento."
                };
                UpdateState(endReason == "ConnectionError" ? VoiceSessionState.Error : VoiceSessionState.Stopped, status);
            }
        }
    }

    private async Task<List<GeminiFunctionResult>> ExecuteVoiceToolCallsAsync(
        string sessionId,
        IReadOnlyList<GeminiFunctionCall> calls,
        CancellationToken cancellationToken)
    {
        var results = new List<GeminiFunctionResult>(calls.Count);
        string auditScopeId = $"voice:{sessionId}";

        foreach (GeminiFunctionCall call in calls)
        {
            Interlocked.Increment(ref _toolCallsCount);

            IAgentTool? tool = null;
            _toolRegistry?.TryGetTool(call.Name, out tool);

            PolicyEvaluation evaluation = await _policyEngine
                .EvaluateAsync(call.Name, tool, call.Arguments, _activeApiKey, cancellationToken)
                .ConfigureAwait(false);

            _store.AppendPolicyAuditEntry(
                auditScopeId,
                call.Name,
                evaluation.RiskLevel,
                evaluation.Decision.ToString(),
                evaluation.ReasonCode);

            if (!evaluation.IsPermitted || tool is null)
            {
                if (evaluation.Decision == PolicyDecision.DeniedToolNotAllowed)
                {
                    _store.AppendToolAuditEntry(
                        auditScopeId,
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

            SanitizedToolOutput sanitized = ToolOutputSanitizer.Sanitize(rawPayload, _activeApiKey);
            string auditSummary = execResult.IsSuccess
                ? (sanitized.WasTruncated ? "OK (Truncated)" : "OK")
                : "ExecutionError";

            _store.AppendToolAuditEntry(
                auditScopeId,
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

    private async Task SendTransportMessageAsync(
        IGeminiLiveTransport transport,
        string json,
        CancellationToken cancellationToken)
    {
        await _sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await transport.SendTextAsync(json, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    private async Task CleanupSessionResourcesAsync(string endReason)
    {
        SafeStopAudioHardware();

        string? sid = _activeSessionId;
        _activeSessionId = null;
        _activeApiKey = null;
        if (sid is not null)
        {
            FinalizeAuditOnce(sid, endReason);
        }

        CancellationTokenSource? cts = _sessionCts;
        _sessionCts = null;
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Ignore.
            }
        }

        IGeminiLiveTransport? transport = _transport;
        _transport = null;
        if (transport is not null)
        {
            using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await transport.CloseAsync(closeCts.Token).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort close.
            }

            await transport.DisposeAsync().ConfigureAwait(false);
        }

        Task? loop = _receiveLoopTask;
        _receiveLoopTask = null;
        if (loop is not null)
        {
            try
            {
                await loop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // Ignore timeout/cancellation during teardown.
            }
        }

        cts?.Dispose();
    }

    private void FinalizeAuditOnce(string sessionId, string endReason)
    {
        if (Interlocked.Exchange(ref _auditFinalized, 1) == 0)
        {
            _store.CompleteVoiceSessionAudit(
                sessionId,
                endReason,
                Volatile.Read(ref _audioChunksSent),
                Volatile.Read(ref _audioChunksReceived),
                Volatile.Read(ref _toolCallsCount));
        }
    }

    private void SafeStopAudioHardware()
    {
        try
        {
            _audioInput.Stop();
        }
        catch
        {
            // Ignore hardware stop errors.
        }

        try
        {
            _audioOutput.Clear();
        }
        catch
        {
            // Ignore hardware clear errors.
        }
    }

    private void UpdateState(VoiceSessionState state, string message)
    {
        State = state;
        bool micActive = _audioInput.IsCapturing && state == VoiceSessionState.Listening;
        StateChanged?.Invoke(this, new VoiceStateSnapshot(state, micActive, message));
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await StopSessionAsync("Disposed").ConfigureAwait(false);
        _disposed = true;
        _audioInput.AudioChunkAvailable -= OnAudioChunkAvailable;
        _policyEngine.KillSwitch.StateChanged -= OnKillSwitchStateChanged;
        _audioInput.Dispose();
        _audioOutput.Dispose();
        _lifecycleGate.Dispose();
        _sendGate.Dispose();
    }
}
