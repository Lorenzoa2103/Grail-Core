using System.Diagnostics;
using Grail.Core.Policy;

namespace Grail.Core.Voice;

/// <summary>
/// Coordinates local-only wake-word detection ("Hey Grail"), command capture with silence timeout,
/// local STT transcription, routing into the existing agent loop (ChatService), voicechat reply mode,
/// and non-duplicated background notifications.
/// No audio is ever sent to the cloud before the wake word (or at all by this coordinator).
/// No raw audio recordings are saved to disk.
/// </summary>
public sealed class VoiceReadyCoordinator : IAsyncDisposable
{
    private const int BytesPerSecond = VoiceAudioFormat.InputSampleRate * (VoiceAudioFormat.BitsPerSample / 8) * VoiceAudioFormat.Channels;
    private const int MaxCommandBufferBytes = BytesPerSecond * 30; // 30s safety cap (~960 KB)
    private const int WakeCooldownMs = 1500;

    private readonly VoiceReadyConfigStore _configStore;
    private readonly IAudioInputDevice _audioInput;
    private readonly IWakeWordEngine _wakeWordEngine;
    private readonly ILocalSpeechTranscriber _transcriber;
    private readonly ITextToSpeechEngine _tts;
    private readonly KillSwitch _killSwitch;
    private readonly SharedKillSwitchState? _sharedKillSwitch;
    private readonly IVoiceReadyAuditSink? _auditSink;
    private readonly TimeProvider _timeProvider;
    private readonly Func<string, CancellationToken, Task<string?>> _commandExecutor;
    private readonly Func<bool> _isWindowClosedOrHidden;
    private readonly Action<string, string, bool>? _toastNotifier;

    private readonly Lock _gate = new();
    private readonly MemoryStream _commandBuffer = new();
    private VoiceReadySettings _settings;
    private VoiceReadyState _state = VoiceReadyState.Off;
    private bool _isMuted;
    private bool _pausedForExternalLiveSession;
    private bool _commandHasSpeech;
    private DateTimeOffset _commandStartedUtc;
    private DateTimeOffset _lastSpeechUtc;
    private DateTimeOffset _lastWakeDetectedUtc = DateTimeOffset.MinValue;
    private CancellationTokenSource? _activeOperationCts;
    private ITimer? _silenceTimer;
    private string? _lastTranscriptPreview;
    private double? _lastWakeConfidence;
    private double _estimatedCpuPercent;
    private long _cpuAccumulatedTicks;
    private double _audioAccumulatedMs;
    private bool _disposed;

    public event EventHandler<VoiceReadySnapshot>? StateChanged;
    public event EventHandler<string>? TranscriptReady;

    public VoiceReadySettings Settings
    {
        get
        {
            lock (_gate)
            {
                return _settings;
            }
        }
    }

    public VoiceReadyState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public VoiceReadySnapshot CurrentSnapshot
    {
        get
        {
            lock (_gate)
            {
                return BuildSnapshotLocked(GetDefaultStatusMessageLocked());
            }
        }
    }

    public VoiceReadyCoordinator(
        VoiceReadyConfigStore configStore,
        IAudioInputDevice audioInput,
        IWakeWordEngine wakeWordEngine,
        ILocalSpeechTranscriber transcriber,
        ITextToSpeechEngine tts,
        KillSwitch killSwitch,
        Func<string, CancellationToken, Task<string?>> commandExecutor,
        SharedKillSwitchState? sharedKillSwitch = null,
        IVoiceReadyAuditSink? auditSink = null,
        TimeProvider? timeProvider = null,
        Func<bool>? isWindowClosedOrHidden = null,
        Action<string, string, bool>? toastNotifier = null)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _audioInput = audioInput ?? throw new ArgumentNullException(nameof(audioInput));
        _wakeWordEngine = wakeWordEngine ?? throw new ArgumentNullException(nameof(wakeWordEngine));
        _transcriber = transcriber ?? throw new ArgumentNullException(nameof(transcriber));
        _tts = tts ?? throw new ArgumentNullException(nameof(tts));
        _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
        _commandExecutor = commandExecutor ?? throw new ArgumentNullException(nameof(commandExecutor));
        _sharedKillSwitch = sharedKillSwitch;
        _auditSink = auditSink;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _isWindowClosedOrHidden = isWindowClosedOrHidden ?? (() => false);
        _toastNotifier = toastNotifier;

        _settings = _configStore.Load().Normalize();
        ApplyPreferredEngine(_settings.PreferredEngine);

        if (IsKillSwitchActive())
        {
            _state = VoiceReadyState.BlockedByKillSwitch;
        }

        _audioInput.AudioChunkAvailable += OnAudioChunkAvailable;
        _killSwitch.StateChanged += OnKillSwitchStateChanged;
    }

    /// <summary>
    /// Starts local wake-word listening only if opt-in is enabled in saved settings and kill switch is off.
    /// </summary>
    public VoiceReadySnapshot InitializeIfEnabled()
    {
        VoiceReadySnapshot snapshot;
        lock (_gate)
        {
            if (_disposed)
            {
                return BuildSnapshotLocked("Chiuso.");
            }

            if (IsKillSwitchActive())
            {
                snapshot = TransitionLocked(VoiceReadyState.BlockedByKillSwitch, "Voce bloccata: stop di emergenza attivo.");
            }
            else if (!_settings.WakeWordEnabled || _pausedForExternalLiveSession)
            {
                snapshot = TransitionLocked(VoiceReadyState.Off, "Microfono spento (wake word disattivata).");
            }
            else
            {
                snapshot = StartWakeListeningLocked("Startup");
            }
        }

        PublishSnapshot(snapshot);
        return snapshot;
    }

    public VoiceReadySnapshot UpdateSettings(VoiceReadySettings updated)
    {
        ArgumentNullException.ThrowIfNull(updated);
        VoiceReadySettings saved = _configStore.Save(updated);

        VoiceReadySnapshot snapshot;
        lock (_gate)
        {
            bool wasWakeEnabled = _settings.WakeWordEnabled;
            _settings = saved;
            ApplyPreferredEngine(saved.PreferredEngine);

            if (IsKillSwitchActive())
            {
                StopAudioAndTimerLocked();
                snapshot = TransitionLocked(VoiceReadyState.BlockedByKillSwitch, "Impostazioni salvate. Voce bloccata dallo stop di emergenza.");
            }
            else if (_pausedForExternalLiveSession)
            {
                snapshot = BuildSnapshotLocked("Impostazioni salvate (in pausa per sessione Gemini Live).");
            }
            else if (saved.WakeWordEnabled && !wasWakeEnabled)
            {
                _isMuted = false;
                snapshot = StartWakeListeningLocked("UserOptIn");
            }
            else if (!saved.WakeWordEnabled && wasWakeEnabled)
            {
                _isMuted = false;
                StopAudioAndTimerLocked();
                CancelActiveOperationLocked();
                snapshot = TransitionLocked(VoiceReadyState.Off, "Wake word disattivata. Microfono spento.");
                RecordAudit("wake_disabled", saved.Sensitivity, null, null, false, "UserOptOut");
            }
            else if (_state == VoiceReadyState.WakeListening)
            {
                snapshot = BuildSnapshotLocked($"In ascolto locale di \"{_settings.WakeWordPhrase}\" ({_wakeWordEngine.EngineName}).");
            }
            else
            {
                snapshot = BuildSnapshotLocked(GetDefaultStatusMessageLocked());
            }
        }

        PublishSnapshot(snapshot);
        return snapshot;
    }

    public VoiceReadySnapshot SetVoiceChatMode(bool enabled)
    {
        VoiceReadySettings current = Settings;
        if (current.VoiceChatModeEnabled == enabled)
        {
            return CurrentSnapshot;
        }

        VoiceReadySnapshot snapshot = UpdateSettings(current with { VoiceChatModeEnabled = enabled });
        if (!enabled)
        {
            SafeStopTts();
            VoiceReadySnapshot? afterStop = null;
            lock (_gate)
            {
                if (_state == VoiceReadyState.Speaking)
                {
                    afterStop = ReturnToIdleOrWakeLocked("Modalità solo testo attiva.");
                }
            }

            if (afterStop is not null)
            {
                PublishSnapshot(afterStop);
                return afterStop;
            }
        }

        return snapshot;
    }

    /// <summary>
    /// Toggles active command listening / voicechat from the microphone button or keyboard shortcut (Ctrl+Alt+V).
    /// </summary>
    public VoiceReadySnapshot ToggleVoiceChat()
    {
        VoiceReadySnapshot snapshot;
        bool shouldStopTts = false;

        lock (_gate)
        {
            if (_disposed)
            {
                return BuildSnapshotLocked("Chiuso.");
            }

            if (IsKillSwitchActive())
            {
                snapshot = TransitionLocked(VoiceReadyState.BlockedByKillSwitch, "Voce bloccata: stop di emergenza attivo.");
            }
            else if (_state is VoiceReadyState.CommandListening or VoiceReadyState.Processing or VoiceReadyState.Speaking)
            {
                shouldStopTts = true;
                CancelActiveOperationLocked();
                _settings = _configStore.Save(_settings with { VoiceChatModeEnabled = false });
                snapshot = ReturnToIdleOrWakeLocked("Voicechat fermata.");
                RecordAudit("voicechat_stopped", _settings.Sensitivity, null, null, false, "UserToggle");
            }
            else
            {
                _isMuted = false;
                _settings = _configStore.Save(_settings with { VoiceChatModeEnabled = true });
                snapshot = StartCommandListeningLocked("ManualToggle", confidence: null);
            }
        }

        if (shouldStopTts)
        {
            SafeStopTts();
        }

        PublishSnapshot(snapshot);
        return snapshot;
    }

    /// <summary>
    /// Starts capturing a single voice command without altering voicechat mode preference.
    /// </summary>
    public VoiceReadySnapshot StartCommandListening(string trigger = "Manual")
    {
        VoiceReadySnapshot snapshot;
        lock (_gate)
        {
            if (_disposed)
            {
                return BuildSnapshotLocked("Chiuso.");
            }

            if (IsKillSwitchActive())
            {
                snapshot = TransitionLocked(VoiceReadyState.BlockedByKillSwitch, "Voce bloccata: stop di emergenza attivo.");
            }
            else
            {
                _isMuted = false;
                snapshot = StartCommandListeningLocked(trigger, confidence: null);
            }
        }

        PublishSnapshot(snapshot);
        return snapshot;
    }

    public VoiceReadySnapshot ToggleMute()
    {
        VoiceReadySnapshot snapshot;
        lock (_gate)
        {
            if (IsKillSwitchActive())
            {
                snapshot = TransitionLocked(VoiceReadyState.BlockedByKillSwitch, "Voce bloccata: stop di emergenza attivo.");
            }
            else if (_isMuted)
            {
                _isMuted = false;
                snapshot = _settings.WakeWordEnabled && !_pausedForExternalLiveSession
                    ? StartWakeListeningLocked("UserUnmute")
                    : TransitionLocked(VoiceReadyState.Off, "Microfono riabilitato (spento in attesa di comando).");
                RecordAudit("mic_unmuted", _settings.Sensitivity, null, null, false, "UserToggle");
            }
            else
            {
                _isMuted = true;
                StopAudioAndTimerLocked();
                CancelActiveOperationLocked();
                SafeStopTts();
                snapshot = TransitionLocked(VoiceReadyState.Muted, "Microfono in muto.");
                RecordAudit("mic_muted", _settings.Sensitivity, null, null, false, "UserToggle");
            }
        }

        PublishSnapshot(snapshot);
        return snapshot;
    }

    /// <summary>
    /// Pauses/resumes local capture while an external Gemini Live session owns the microphone.
    /// </summary>
    public void SetPausedForExternalLiveSession(bool paused)
    {
        VoiceReadySnapshot? snapshot = null;
        lock (_gate)
        {
            if (_pausedForExternalLiveSession == paused)
            {
                return;
            }

            _pausedForExternalLiveSession = paused;
            if (paused)
            {
                StopAudioAndTimerLocked();
                CancelActiveOperationLocked();
                SafeStopTts();
                if (_state is VoiceReadyState.WakeListening or VoiceReadyState.CommandListening)
                {
                    snapshot = TransitionLocked(VoiceReadyState.Off, "In pausa durante sessione Gemini Live.");
                }
            }
            else if (!IsKillSwitchActive() && _settings.WakeWordEnabled && !_isMuted)
            {
                snapshot = StartWakeListeningLocked("ResumeAfterLive");
            }
        }

        if (snapshot is not null)
        {
            PublishSnapshot(snapshot);
        }
    }

    /// <summary>
    /// Speaks an assistant reply when voicechat mode is enabled (voice + text); otherwise stays silent (text only).
    /// Never emits a duplicate Windows toast.
    /// </summary>
    public Task<ChatReplyDelivery> HandleChatReplyAsync(string? replyText, CancellationToken cancellationToken = default) =>
        HandleChatReplyInternalAsync(replyText, finishOnComplete: true, cancellationToken);

    private async Task<ChatReplyDelivery> HandleChatReplyInternalAsync(
        string? replyText,
        bool finishOnComplete,
        CancellationToken cancellationToken)
    {
        ChatReplyDelivery decision;
        lock (_gate)
        {
            decision = VoiceResponseRouter.DecideChatReply(
                _settings.VoiceChatModeEnabled,
                _isMuted,
                IsKillSwitchActive());
        }

        if (decision.SpeakVoice && !string.IsNullOrWhiteSpace(replyText))
        {
            await SpeakTextInternalAsync(replyText, cancellationToken, finishOnComplete).ConfigureAwait(false);
        }

        return decision;
    }

    /// <summary>
    /// Routes a background/system notification: speaks ONLY for background activity or closed/hidden window
    /// when voicechat mode is ON, and NEVER duplicates voice + Windows toast.
    /// </summary>
    public async Task<NotificationDelivery> RouteNotificationAsync(
        string title,
        string message,
        bool isBackgroundActivity = true,
        bool isError = false,
        CancellationToken cancellationToken = default)
    {
        bool hidden = SafeIsWindowHidden();
        NotificationDelivery decision;
        lock (_gate)
        {
            decision = VoiceResponseRouter.DecideNotification(
                isBackgroundActivity: isBackgroundActivity,
                isWindowClosedOrHidden: hidden,
                voiceChatModeEnabled: _settings.VoiceChatModeEnabled,
                isMuted: _isMuted,
                isAlreadySpeaking: _tts.IsSpeaking || _state == VoiceReadyState.Speaking,
                isKillSwitchEngaged: IsKillSwitchActive());
        }

        if (decision.SpeakVoice)
        {
            string spoken = string.IsNullOrWhiteSpace(title) ? message : $"{title}. {message}";
            bool spokeOk = await SpeakTextInternalAsync(spoken, cancellationToken).ConfigureAwait(false);
            if (!spokeOk && !IsKillSwitchActive())
            {
                _toastNotifier?.Invoke(title, message, isError);
            }
        }
        else if (decision.ShowWindowsNotification)
        {
            _toastNotifier?.Invoke(title, message, isError);
        }

        return decision;
    }

    public IReadOnlyList<VoiceEngineDiagnostics> GetEngineDiagnostics()
    {
        if (_wakeWordEngine is CompositeWakeWordEngine composite)
        {
            return composite.GetDiagnostics();
        }

        return [new VoiceEngineDiagnostics(_wakeWordEngine.Kind, _wakeWordEngine.EngineName, _wakeWordEngine.IsAvailable, _wakeWordEngine.AvailabilityNote)];
    }

    public (bool IsAvailable, string EngineName, string Note) GetTranscriberStatus() =>
        (_transcriber.IsAvailable, _transcriber.EngineName, _transcriber.AvailabilityNote);

    private void OnAudioChunkAvailable(object? sender, ReadOnlyMemory<byte> chunk)
    {
        if (chunk.IsEmpty || _disposed || IsKillSwitchActive())
        {
            return;
        }

        VoiceReadySnapshot? snapshotToPublish = null;
        double chunkMs = (chunk.Length * 1000.0) / BytesPerSecond;
        DateTimeOffset now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            if (_state == VoiceReadyState.WakeListening)
            {
                long startTicks = Stopwatch.GetTimestamp();
                double rms = EnergyVadGate.ComputeRmsNormalized(chunk.Span);
                WakeWordDetectionResult detection = WakeWordDetectionResult.None(_wakeWordEngine.EngineName);

                // Pre-gate on silence to keep CPU near zero when the room is quiet.
                if (rms >= EnergyVadGate.DefaultSpeechRmsThreshold * 0.6)
                {
                    detection = _wakeWordEngine.ProcessAudioChunk(chunk.Span, _settings.DetectionThreshold);
                }

                UpdateCpuEstimateLocked(Stopwatch.GetTimestamp() - startTicks, chunkMs);

                bool cooldownPassed = (now - _lastWakeDetectedUtc).TotalMilliseconds >= WakeCooldownMs;
                if (detection.Detected && cooldownPassed)
                {
                    _lastWakeDetectedUtc = now;
                    _lastWakeConfidence = detection.Confidence;
                    _wakeWordEngine.Reset();
                    snapshotToPublish = StartCommandListeningLocked("WakeWord", detection.Confidence);
                }
            }
            else if (_state == VoiceReadyState.CommandListening)
            {
                int remaining = MaxCommandBufferBytes - (int)_commandBuffer.Length;
                if (remaining > 0)
                {
                    int toWrite = Math.Min(remaining, chunk.Length);
                    _commandBuffer.Write(chunk.Span[..toWrite]);
                }

                if (EnergyVadGate.IsSpeech(chunk.Span))
                {
                    _commandHasSpeech = true;
                    _lastSpeechUtc = now;
                }

                if (_commandBuffer.Length >= MaxCommandBufferBytes)
                {
                    snapshotToPublish = BeginFinalizeCommandLocked("MaxDuration");
                }
            }
        }

        if (snapshotToPublish is not null)
        {
            PublishSnapshot(snapshotToPublish);
        }
    }

    private void OnSilenceTimerTick(object? state)
    {
        VoiceReadySnapshot? snapshot = null;
        lock (_gate)
        {
            if (_disposed || _state != VoiceReadyState.CommandListening)
            {
                return;
            }

            if (IsKillSwitchActive())
            {
                StopAudioAndTimerLocked();
                snapshot = TransitionLocked(VoiceReadyState.BlockedByKillSwitch, "Voce interrotta dallo stop di emergenza.");
            }
            else
            {
                DateTimeOffset now = _timeProvider.GetUtcNow();
                double silentSeconds = (now - _lastSpeechUtc).TotalSeconds;
                if (silentSeconds >= _settings.SilenceTimeoutSeconds)
                {
                    snapshot = BeginFinalizeCommandLocked("SilenceTimeout");
                }
            }
        }

        if (snapshot is not null)
        {
            PublishSnapshot(snapshot);
        }
    }

    private VoiceReadySnapshot StartWakeListeningLocked(string reason)
    {
        if (!_wakeWordEngine.IsAvailable)
        {
            StopAudioAndTimerLocked();
            _estimatedCpuPercent = 0;
            RecordAudit("wake_unavailable", _settings.Sensitivity, null, null, false, "EngineUnavailable");
            return TransitionLocked(VoiceReadyState.Error, _wakeWordEngine.AvailabilityNote);
        }

        try
        {
            _commandBuffer.SetLength(0);
            DisposeSilenceTimerLocked();
            _wakeWordEngine.Reset();
            if (!_audioInput.IsCapturing)
            {
                _audioInput.Start();
            }

            RecordAudit("wake_started", _settings.Sensitivity, null, null, false, reason);
            return TransitionLocked(
                VoiceReadyState.WakeListening,
                $"In ascolto locale di \"{_settings.WakeWordPhrase}\" ({_wakeWordEngine.EngineName}). Nessun audio inviato fuori.");
        }
        catch (Exception ex)
        {
            SafeStopAudio();
            _estimatedCpuPercent = 0;
            RecordAudit("wake_error", _settings.Sensitivity, null, null, false, "MicOpenFailed");
            return TransitionLocked(VoiceReadyState.Error, $"Impossibile aprire il microfono: {ex.Message}");
        }
    }

    private VoiceReadySnapshot StartCommandListeningLocked(string trigger, double? confidence)
    {
        try
        {
            CancelActiveOperationLocked();
            SafeStopTts();
            _commandBuffer.SetLength(0);
            _commandHasSpeech = false;
            DateTimeOffset now = _timeProvider.GetUtcNow();
            _commandStartedUtc = now;
            _lastSpeechUtc = now;

            if (!_audioInput.IsCapturing)
            {
                _audioInput.Start();
            }

            DisposeSilenceTimerLocked();
            _silenceTimer = _timeProvider.CreateTimer(
                OnSilenceTimerTick,
                null,
                TimeSpan.FromMilliseconds(250),
                TimeSpan.FromMilliseconds(250));

            RecordAudit("command_started", _settings.Sensitivity, confidence, null, false, trigger);
            return TransitionLocked(
                VoiceReadyState.CommandListening,
                $"In ascolto del comando... (chiusura automatica dopo {_settings.SilenceTimeoutSeconds}s di silenzio)");
        }
        catch (Exception ex)
        {
            SafeStopAudio();
            RecordAudit("command_error", _settings.Sensitivity, confidence, null, false, "MicOpenFailed");
            return TransitionLocked(VoiceReadyState.Error, $"Impossibile aprire il microfono: {ex.Message}");
        }
    }

    private VoiceReadySnapshot BeginFinalizeCommandLocked(string reason)
    {
        DisposeSilenceTimerLocked();
        int durationMs = (int)Math.Clamp((_timeProvider.GetUtcNow() - _commandStartedUtc).TotalMilliseconds, 0, int.MaxValue);
        bool hasSpeech = _commandHasSpeech && _commandBuffer.Length > 0;
        byte[] capturedPcm = hasSpeech ? _commandBuffer.ToArray() : [];
        _commandBuffer.SetLength(0);
        _commandHasSpeech = false;

        if (!hasSpeech)
        {
            RecordAudit("silence_timeout", _settings.Sensitivity, _lastWakeConfidence, durationMs, false, reason);
            return ReturnToIdleOrWakeLocked("Nessun comando rilevato (timeout silenzio). Chiusura pulita.");
        }

        // Stop mic during transcription/execution so Grail does not listen to itself.
        SafeStopAudio();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_killSwitch.Token);
        _activeOperationCts = cts;
        VoiceReadySnapshot processingSnapshot = TransitionLocked(VoiceReadyState.Processing, "Trascrizione locale del comando...");
        _ = Task.Run(() => ProcessCapturedCommandAsync(capturedPcm, durationMs, reason, cts));
        return processingSnapshot;
    }

    private async Task ProcessCapturedCommandAsync(byte[] pcmBytes, int durationMs, string captureReason, CancellationTokenSource cts)
    {
        CancellationToken ct = cts.Token;
        try
        {
            if (!_transcriber.IsAvailable)
            {
                RecordAudit("transcribe_unavailable", Settings.Sensitivity, null, durationMs, false, "TranscriberUnavailable");
                FinishToIdleOrWake(_transcriber.AvailabilityNote, isError: true);
                return;
            }

            VoiceCommandTranscriptResult result = await _transcriber.TranscribeAsync(pcmBytes, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || IsKillSwitchActive())
            {
                return;
            }

            string transcript = result.Transcript?.Trim() ?? string.Empty;
            if (!result.IsSuccess || string.IsNullOrWhiteSpace(transcript))
            {
                RecordAudit("transcript_empty", Settings.Sensitivity, null, durationMs, false, captureReason);
                string msg = string.IsNullOrWhiteSpace(result.ErrorMessage)
                    ? "Non ho capito il comando. Riprova."
                    : result.ErrorMessage;
                FinishToIdleOrWake(msg, isError: false);
                return;
            }

            lock (_gate)
            {
                _lastTranscriptPreview = transcript.Length > 200 ? transcript[..200] + "…" : transcript;
            }

            RecordAudit("command_transcribed", Settings.Sensitivity, _lastWakeConfidence, durationMs, hadTranscript: true, captureReason);
            TranscriptReady?.Invoke(this, transcript);

            VoiceReadySnapshot execSnapshot;
            lock (_gate)
            {
                execSnapshot = TransitionLocked(VoiceReadyState.Processing, $"Comando ricevuto: \"{transcript}\" — esecuzione...");
            }

            PublishSnapshot(execSnapshot);

            string? reply = await _commandExecutor(transcript, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || IsKillSwitchActive())
            {
                return;
            }

            ChatReplyDelivery delivery = await HandleChatReplyInternalAsync(reply, finishOnComplete: false, ct).ConfigureAwait(false);
            RecordAudit("command_completed", Settings.Sensitivity, null, durationMs, hadTranscript: true, delivery.SpeakVoice ? "VoiceAndText" : "TextOnly");

            if (!IsKillSwitchActive())
            {
                FinishToIdleOrWake(delivery.SpeakVoice ? "Risposta completata." : "Comando completato.", isError: false);
            }
        }
        catch (OperationCanceledException)
        {
            if (IsKillSwitchActive())
            {
                return;
            }

            FinishToIdleOrWake("Comando vocale annullato.", isError: false);
        }
        catch (Exception ex)
        {
            RecordAudit("command_failed", Settings.Sensitivity, null, durationMs, false, "ExecutionError");
            FinishToIdleOrWake($"Errore elaborazione comando vocale: {ex.Message}", isError: true);
        }
        finally
        {
            // Clear reference if still current; raw PCM is never saved to disk.
            Array.Clear(pcmBytes);
            lock (_gate)
            {
                if (ReferenceEquals(_activeOperationCts, cts))
                {
                    _activeOperationCts = null;
                }
            }

            cts.Dispose();
        }
    }

    private async Task<bool> SpeakTextInternalAsync(string text, CancellationToken cancellationToken, bool finishOnComplete = true)
    {
        if (IsKillSwitchActive() || _disposed || string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        VoiceReadySnapshot speakingSnapshot;
        lock (_gate)
        {
            SafeStopAudio();
            speakingSnapshot = TransitionLocked(VoiceReadyState.Speaking, "Grail sta parlando...");
        }

        PublishSnapshot(speakingSnapshot);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _killSwitch.Token);
        try
        {
            await _tts.SpeakAsync(text, linked.Token).ConfigureAwait(false);
            if (finishOnComplete)
            {
                FinishToIdleOrWake("Risposta completata.", isError: false);
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            if (!IsKillSwitchActive())
            {
                FinishToIdleOrWake("Riproduzione vocale interrotta.", isError: false);
            }

            return false;
        }
        catch
        {
            FinishToIdleOrWake("Sintesi vocale locale non riuscita.", isError: false);
            return false;
        }
    }

    private void FinishToIdleOrWake(string message, bool isError)
    {
        VoiceReadySnapshot snapshot;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (IsKillSwitchActive())
            {
                snapshot = TransitionLocked(VoiceReadyState.BlockedByKillSwitch, "Voce bloccata: stop di emergenza attivo.");
            }
            else if (isError && !_settings.WakeWordEnabled)
            {
                snapshot = TransitionLocked(VoiceReadyState.Error, message);
            }
            else
            {
                snapshot = ReturnToIdleOrWakeLocked(message);
            }
        }

        PublishSnapshot(snapshot);
    }

    private VoiceReadySnapshot ReturnToIdleOrWakeLocked(string statusMessage)
    {
        DisposeSilenceTimerLocked();
        _commandBuffer.SetLength(0);

        if (_isMuted)
        {
            SafeStopAudio();
            return TransitionLocked(VoiceReadyState.Muted, "Microfono in muto.");
        }

        if (_settings.WakeWordEnabled && !_pausedForExternalLiveSession && _wakeWordEngine.IsAvailable)
        {
            VoiceReadySnapshot wake = StartWakeListeningLocked("ReturnToWake");
            return wake with { StatusMessage = statusMessage };
        }

        SafeStopAudio();
        _estimatedCpuPercent = 0;
        return TransitionLocked(VoiceReadyState.Off, statusMessage);
    }

    private void OnKillSwitchStateChanged(object? sender, bool isEngaged)
    {
        VoiceReadySnapshot snapshot;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (isEngaged)
            {
                StopAudioAndTimerLocked();
                CancelActiveOperationLocked();
                SafeStopTts();
                _wakeWordEngine.Reset();
                _estimatedCpuPercent = 0;
                RecordAudit("kill_switch_cutoff", _settings.Sensitivity, null, null, false, "KillSwitch");
                snapshot = TransitionLocked(VoiceReadyState.BlockedByKillSwitch, "Stop di emergenza attivo: microfono e voce tagliati subito.");
            }
            else
            {
                snapshot = ReturnToIdleOrWakeLocked("Stop di emergenza rimosso.");
            }
        }

        PublishSnapshot(snapshot);
    }

    private void UpdateCpuEstimateLocked(long elapsedTicks, double chunkMs)
    {
        _cpuAccumulatedTicks += elapsedTicks;
        _audioAccumulatedMs += chunkMs;
        if (_audioAccumulatedMs >= 1000.0)
        {
            double cpuMs = (_cpuAccumulatedTicks * 1000.0) / Stopwatch.Frequency;
            _estimatedCpuPercent = Math.Round(Math.Clamp((cpuMs / _audioAccumulatedMs) * 100.0, 0.0, 100.0), 2);
            _cpuAccumulatedTicks = 0;
            _audioAccumulatedMs = 0;
        }
    }

    private void ApplyPreferredEngine(WakeWordEngineKind preferred)
    {
        if (_wakeWordEngine is CompositeWakeWordEngine composite)
        {
            composite.SetPreferred(preferred);
        }
    }

    private bool IsKillSwitchActive() =>
        _killSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() == true);

    private bool SafeIsWindowHidden()
    {
        try
        {
            return _isWindowClosedOrHidden();
        }
        catch
        {
            return true;
        }
    }

    private void StopAudioAndTimerLocked()
    {
        DisposeSilenceTimerLocked();
        _commandBuffer.SetLength(0);
        _commandHasSpeech = false;
        SafeStopAudio();
        try { _wakeWordEngine.StopWorker(); } catch { }
    }

    private void DisposeSilenceTimerLocked()
    {
        _silenceTimer?.Dispose();
        _silenceTimer = null;
    }

    private void CancelActiveOperationLocked()
    {
        if (_activeOperationCts is not null)
        {
            try
            {
                _activeOperationCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Ignore.
            }
        }
    }

    private void SafeStopAudio()
    {
        try
        {
            _audioInput.Stop();
        }
        catch
        {
            // Ignore hardware stop errors.
        }
    }

    private void SafeStopTts()
    {
        try
        {
            _tts.Stop();
        }
        catch
        {
            // Ignore TTS stop errors.
        }
    }

    private VoiceReadySnapshot TransitionLocked(VoiceReadyState newState, string statusMessage)
    {
        _state = newState;
        return BuildSnapshotLocked(statusMessage);
    }

    private VoiceReadySnapshot BuildSnapshotLocked(string statusMessage)
    {
        bool micActive = _audioInput.IsCapturing && _state is VoiceReadyState.WakeListening or VoiceReadyState.CommandListening;
        string engineName = _state == VoiceReadyState.Off ? "Spento" : _wakeWordEngine.EngineName;
        return new VoiceReadySnapshot(
            State: _state,
            IsMicrophoneHardwareActive: micActive,
            IsWakeWordArmed: _state == VoiceReadyState.WakeListening,
            IsVoiceChatModeEnabled: _settings.VoiceChatModeEnabled,
            IsMuted: _isMuted,
            IsSendingAudioToCloud: false,
            ActiveEngineName: engineName,
            StatusMessage: statusMessage,
            BadgeText: VoiceReadySnapshot.FormatBadgeText(_state, _settings.WakeWordPhrase),
            LastTranscriptPreview: _lastTranscriptPreview,
            LastWakeConfidence: _lastWakeConfidence,
            EstimatedCpuPercent: _estimatedCpuPercent);
    }

    private string GetDefaultStatusMessageLocked() =>
        _state switch
        {
            VoiceReadyState.WakeListening => $"In ascolto locale di \"{_settings.WakeWordPhrase}\" ({_wakeWordEngine.EngineName}).",
            VoiceReadyState.CommandListening => "In ascolto del comando...",
            VoiceReadyState.Processing => "Elaborazione comando vocale...",
            VoiceReadyState.Speaking => "Grail sta parlando...",
            VoiceReadyState.Muted => "Microfono in muto.",
            VoiceReadyState.BlockedByKillSwitch => "Voce bloccata: stop di emergenza attivo.",
            VoiceReadyState.Error => _wakeWordEngine.AvailabilityNote,
            _ => _settings.VoiceChatModeEnabled ? "Voicechat pronta (voce + testo)." : "Microfono spento (solo testo)."
        };

    private void RecordAudit(string eventKind, double sensitivity, double? confidence, int? durationMs, bool hadTranscript, string reasonCode)
    {
        try
        {
            _auditSink?.AppendVoiceReadyAudit(
                eventKind: eventKind,
                engineName: _wakeWordEngine.EngineName,
                stateAfter: _state.ToString(),
                sensitivity: sensitivity,
                confidence: confidence,
                durationMs: durationMs,
                hadTranscript: hadTranscript,
                voiceChatMode: _settings.VoiceChatModeEnabled,
                reasonCode: reasonCode);
        }
        catch
        {
            // Never crash voice pipeline on audit write failure.
        }
    }

    private void PublishSnapshot(VoiceReadySnapshot snapshot) =>
        StateChanged?.Invoke(this, snapshot);

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return ValueTask.CompletedTask;
            }

            _disposed = true;
            StopAudioAndTimerLocked();
            CancelActiveOperationLocked();
        }

        SafeStopTts();
        _audioInput.AudioChunkAvailable -= OnAudioChunkAvailable;
        _killSwitch.StateChanged -= OnKillSwitchStateChanged;
        _audioInput.Dispose();
        _wakeWordEngine.Dispose();
        _transcriber.Dispose();
        _tts.Dispose();
        _commandBuffer.Dispose();
        return ValueTask.CompletedTask;
    }
}
