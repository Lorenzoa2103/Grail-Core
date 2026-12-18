using System.Security.Cryptography;
using Grail.Core.AgentLink;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Storage;
using Grail.Core.UiAutomation;
using Grail.Core.Vision;

namespace Grail.Core.Remote;

/// <summary>
/// Opt-in, privacy-first remote screen projection service for Dashboard PC2.
/// - Off by default; captures ONLY when explicitly enabled AND a remote viewer lease is active.
/// - Strictly in-memory: NEVER saves screenshots to disk.
/// - Automatic privacy pause via Task 39 SensitiveScreenDetection (passwords, payment cards, OTP, password managers):
///   sends zero pixels and wipes any previous frame on the backend.
/// - Encrypts every frame end-to-end with AES-256-GCM (Pc2ScreenCrypto) before upload.
/// - Deduplicates unchanged frames via SHA-256 hash so static screens use minimal bandwidth/CPU.
/// - Immediate stop on Kill Switch.
/// </summary>
public sealed class Pc2ScreenProjectionService : IAsyncDisposable
{
    public const int DefaultMaxWidth = 1024;
    public const int DefaultMaxHeight = 576;
    private static readonly TimeSpan ActiveCaptureInterval = TimeSpan.FromMilliseconds(2200);
    private static readonly TimeSpan FastDirectCaptureInterval = TimeSpan.FromMilliseconds(650);
    private static readonly TimeSpan StaticCaptureInterval = TimeSpan.FromMilliseconds(4500);
    private static readonly TimeSpan IdleStandbyInterval = TimeSpan.FromMilliseconds(2500);

    private readonly IUiAutomationBackend _uiBackend;
    private readonly Func<SensitiveScreenDetection> _sensitivityChecker;
    private readonly Func<string?> _activeWindowTitleProvider;
    private readonly Func<Pc2ScreenFrameUploadPayload, CancellationToken, Task<AgentLinkOperationResult>> _frameUploader;
    private readonly Func<(string DeviceId, string? ApiKey)> _credentialsProvider;
    private readonly KillSwitch _killSwitch;
    private readonly SqliteChatStore? _auditStore;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _captureGate = new(1, 1);
    private readonly bool _autoStartLoop;

    private Pc2ScreenProjectionStatus _status = Pc2ScreenProjectionStatus.Off;
    private bool _enabled;
    private bool _viewerLeaseActive;
    private bool _fastDirectMode;
    private long _frameSeq;
    private string? _lastFrameSha256;
    private bool _lastSentPrivacyPaused;
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private bool _disposed;

    public event EventHandler<Pc2ScreenProjectionStatus>? StatusChanged;

    public Pc2ScreenProjectionStatus Status
    {
        get
        {
            lock (_gate)
            {
                return _status;
            }
        }
    }

    public bool IsEnabled
    {
        get
        {
            lock (_gate)
            {
                return _enabled;
            }
        }
    }

    public Pc2ScreenProjectionService(
        IUiAutomationBackend uiBackend,
        Func<SensitiveScreenDetection> sensitivityChecker,
        Func<string?> activeWindowTitleProvider,
        Func<Pc2ScreenFrameUploadPayload, CancellationToken, Task<AgentLinkOperationResult>> frameUploader,
        Func<(string DeviceId, string? ApiKey)> credentialsProvider,
        KillSwitch killSwitch,
        SqliteChatStore? auditStore = null,
        TimeProvider? timeProvider = null,
        bool autoStartLoop = true)
    {
        _uiBackend = uiBackend ?? throw new ArgumentNullException(nameof(uiBackend));
        _sensitivityChecker = sensitivityChecker ?? throw new ArgumentNullException(nameof(sensitivityChecker));
        _activeWindowTitleProvider = activeWindowTitleProvider ?? throw new ArgumentNullException(nameof(activeWindowTitleProvider));
        _frameUploader = frameUploader ?? throw new ArgumentNullException(nameof(frameUploader));
        _credentialsProvider = credentialsProvider ?? throw new ArgumentNullException(nameof(credentialsProvider));
        _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
        _auditStore = auditStore;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _autoStartLoop = autoStartLoop;

        _killSwitch.StateChanged += OnKillSwitchStateChanged;
    }

    public Pc2ScreenProjectionStatus SetEnabled(bool enabled)
    {
        Pc2ScreenProjectionStatus snapshot;
        lock (_gate)
        {
            if (_disposed)
            {
                return _status;
            }

            _enabled = enabled;
            if (!enabled)
            {
                StopLoopLocked();
                _lastFrameSha256 = null;
                _lastSentPrivacyPaused = false;
                snapshot = SetStatusLocked(Pc2ScreenProjectionStatus.Off);
            }
            else if (_killSwitch.IsEngaged)
            {
                StopLoopLocked();
                snapshot = SetStatusLocked(new Pc2ScreenProjectionStatus(
                    Enabled: true,
                    State: Pc2ScreenProjectionState.BlockedKillSwitch,
                    Message: "Proiezione schermo bloccata dallo Stop emergenza."));
            }
            else
            {
                if (_autoStartLoop)
                {
                    StartLoopLocked();
                }
                snapshot = SetStatusLocked(new Pc2ScreenProjectionStatus(
                    Enabled: true,
                    State: _viewerLeaseActive ? Pc2ScreenProjectionState.Streaming : Pc2ScreenProjectionState.StandbyWaitingViewer,
                    Message: _viewerLeaseActive
                        ? "Proiezione schermo cifrata attiva verso la Dashboard PC2 (solo in RAM)."
                        : "Pronta: la proiezione parte solo quando la attivi nella Dashboard PC2 (nessuno screenshot salvato)."));
            }
        }

        _auditStore?.RecordAgentLinkAudit(
            operation: "pc2_screen_toggle",
            triggerSource: "ui",
            isSuccess: true,
            httpStatusCode: null,
            messageId: null,
            outcome: enabled ? "enabled" : "disabled",
            itemsCount: 0,
            summary: enabled ? "Pc2ScreenProjectionEnabled" : "Pc2ScreenProjectionDisabled");

        PublishStatus(snapshot);
        return snapshot;
    }

    public void SetFastDirectMode(bool enabled)
    {
        lock (_gate)
        {
            _fastDirectMode = enabled;
        }
    }

    public void SetViewerLeaseActive(bool active)
    {
        Pc2ScreenProjectionStatus? toPublish = null;
        lock (_gate)
        {
            if (_viewerLeaseActive == active)
            {
                return;
            }

            _viewerLeaseActive = active;
            if (!active)
            {
                _lastFrameSha256 = null;
                _lastSentPrivacyPaused = false;
            }

            if (_enabled && !_killSwitch.IsEngaged)
            {
                toPublish = SetStatusLocked(new Pc2ScreenProjectionStatus(
                    Enabled: true,
                    State: active ? Pc2ScreenProjectionState.Streaming : Pc2ScreenProjectionState.StandbyWaitingViewer,
                    Message: active
                        ? "Proiezione schermo cifrata attiva verso la Dashboard PC2 (solo in RAM)."
                        : "In attesa di visualizzazione dalla Dashboard PC2 (nessuno screenshot salvato).",
                    FramesSent: _status.FramesSent,
                    LastFrameUtc: _status.LastFrameUtc));
            }
        }

        if (toPublish is not null)
        {
            PublishStatus(toPublish);
        }
    }

    /// <summary>
    /// Executes a single deterministic capture/encrypt/upload tick.
    /// Returns true if a frame or privacy signal was uploaded, false if skipped (off, no viewer, unchanged, or blocked).
    /// </summary>
    public async Task<bool> CaptureAndPushOnceAsync(CancellationToken cancellationToken = default)
    {
        await _captureGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await CaptureAndPushOnceCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _captureGate.Release();
        }
    }

    private async Task<bool> CaptureAndPushOnceCoreAsync(CancellationToken cancellationToken)
    {
        bool enabled;
        bool viewerActive;
        lock (_gate)
        {
            enabled = _enabled;
            viewerActive = _viewerLeaseActive;
        }

        if (!enabled)
        {
            return false;
        }

        if (_killSwitch.IsEngaged)
        {
            PublishAndSetStatus(new Pc2ScreenProjectionStatus(
                Enabled: true,
                State: Pc2ScreenProjectionState.BlockedKillSwitch,
                Message: "Proiezione schermo bloccata dallo Stop emergenza.",
                FramesSent: Status.FramesSent,
                LastFrameUtc: Status.LastFrameUtc));
            return false;
        }

        if (!viewerActive)
        {
            return false;
        }

        (string deviceId, string? apiKey) = _credentialsProvider();
        if (string.IsNullOrWhiteSpace(deviceId) || string.IsNullOrWhiteSpace(apiKey))
        {
            return false;
        }

        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();

        // 1. Privacy check FIRST (Task 39 SensitiveScreenGuard): never capture pixels on sensitive fields.
        SensitiveScreenDetection sensitivity = _sensitivityChecker();
        if (sensitivity.IsSensitive)
        {
            string reasonText = FormatPrivacyReason(sensitivity.Reason);
            bool alreadySentPause;
            long seq;
            lock (_gate)
            {
                alreadySentPause = _lastSentPrivacyPaused;
                _lastFrameSha256 = null;
                seq = ++_frameSeq;
            }

            PublishAndSetStatus(new Pc2ScreenProjectionStatus(
                Enabled: true,
                State: Pc2ScreenProjectionState.PausedPrivacy,
                Message: $"Schermo oscurato automaticamente per privacy ({reasonText}).",
                FramesSent: Status.FramesSent,
                LastFrameUtc: nowUtc,
                PrivacyReason: reasonText));

            if (alreadySentPause)
            {
                return false;
            }

            var privacyPayload = new Pc2ScreenFrameUploadPayload(
                DeviceId: deviceId,
                FrameSeq: seq,
                CapturedUtc: nowUtc,
                PrivacyPaused: true,
                PrivacyReason: reasonText,
                ActiveWindowTitle: null,
                ContentType: "image/png",
                Width: 0,
                Height: 0,
                FrameSha256Prefix: null,
                Algorithm: Pc2ScreenCrypto.CipherAlgorithm,
                NonceBase64: null,
                CiphertextBase64: null,
                TagBase64: null);

            AgentLinkOperationResult pauseRes = await _frameUploader(privacyPayload, cancellationToken).ConfigureAwait(false);
            if (pauseRes.IsSuccess)
            {
                lock (_gate)
                {
                    _lastSentPrivacyPaused = true;
                }
            }

            _auditStore?.RecordAgentLinkAudit(
                operation: "pc2_screen_privacy_pause",
                triggerSource: "pc2_screen",
                isSuccess: pauseRes.IsSuccess,
                httpStatusCode: pauseRes.HttpStatusCode,
                messageId: null,
                outcome: "privacy_paused",
                itemsCount: 0,
                summary: $"Reason={sensitivity.Reason}");

            return pauseRes.IsSuccess;
        }

        // 2. Capture screen strictly in memory (never written to disk).
        UiBackendScreenshotData shot = _uiBackend.CaptureScreenshot(null, DefaultMaxWidth, DefaultMaxHeight);
        if (!shot.IsSuccess || shot.PngBytes is null || shot.PngBytes.Length == 0)
        {
            PublishAndSetStatus(new Pc2ScreenProjectionStatus(
                Enabled: true,
                State: Pc2ScreenProjectionState.Error,
                Message: shot.Message ?? "Impossibile catturare lo schermo in memoria.",
                FramesSent: Status.FramesSent,
                LastFrameUtc: Status.LastFrameUtc));
            return false;
        }

        byte[] rawBytes = shot.PngBytes;
        try
        {
            string fullHash = Convert.ToHexStringLower(SHA256.HashData(rawBytes));
            string hashPrefix = fullHash[..12];

            lock (_gate)
            {
                if (!_lastSentPrivacyPaused && string.Equals(_lastFrameSha256, fullHash, StringComparison.Ordinal))
                {
                    // Screen unchanged: skip upload to save CPU and bandwidth.
                    return false;
                }
            }

            long seq = Interlocked.Increment(ref _frameSeq);
            string? rawTitle = _activeWindowTitleProvider();
            string? safeTitle = string.IsNullOrWhiteSpace(rawTitle)
                ? null
                : SecretRedactor.Redact(rawTitle.Trim(), apiKey);
            if (safeTitle is not null && safeTitle.Length > 120)
            {
                safeTitle = safeTitle[..120];
            }

            (string nonceB64, string cipherB64, string tagB64) = Pc2ScreenCrypto.EncryptFrame(
                rawBytes,
                apiKey,
                deviceId,
                seq,
                nowUtc,
                "image/png",
                shot.Width,
                shot.Height);

            var payload = new Pc2ScreenFrameUploadPayload(
                DeviceId: deviceId,
                FrameSeq: seq,
                CapturedUtc: nowUtc,
                PrivacyPaused: false,
                PrivacyReason: null,
                ActiveWindowTitle: safeTitle,
                ContentType: "image/png",
                Width: shot.Width,
                Height: shot.Height,
                FrameSha256Prefix: hashPrefix,
                Algorithm: Pc2ScreenCrypto.CipherAlgorithm,
                NonceBase64: nonceB64,
                CiphertextBase64: cipherB64,
                TagBase64: tagB64);

            AgentLinkOperationResult uploadRes = await _frameUploader(payload, cancellationToken).ConfigureAwait(false);
            if (!uploadRes.IsSuccess)
            {
                return false;
            }

            long sentCount;
            lock (_gate)
            {
                _lastFrameSha256 = fullHash;
                _lastSentPrivacyPaused = false;
                sentCount = _status.FramesSent + 1;
            }

            PublishAndSetStatus(new Pc2ScreenProjectionStatus(
                Enabled: true,
                State: Pc2ScreenProjectionState.Streaming,
                Message: "Proiezione schermo cifrata attiva (solo in RAM, mai salvata su disco).",
                FramesSent: sentCount,
                LastFrameUtc: nowUtc));

            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rawBytes);
        }
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        int unchangedStreak = 0;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                bool activeViewer;
                lock (_gate)
                {
                    if (!_enabled)
                    {
                        break;
                    }

                    activeViewer = _viewerLeaseActive;
                }

                if (!activeViewer || _killSwitch.IsEngaged)
                {
                    await Task.Delay(IdleStandbyInterval, _timeProvider, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                bool uploaded = false;
                try
                {
                    uploaded = await CaptureAndPushOnceAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    // Resilient loop: keep going on transient network error.
                }

                bool fastDirect;
                lock (_gate)
                {
                    fastDirect = _fastDirectMode;
                }

                unchangedStreak = uploaded ? 0 : Math.Min(unchangedStreak + 1, 10);
                TimeSpan activeDelay = fastDirect ? FastDirectCaptureInterval : ActiveCaptureInterval;
                TimeSpan delay = unchangedStreak >= 2 ? StaticCaptureInterval : activeDelay;
                await Task.Delay(delay, _timeProvider, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on stop/dispose.
        }
    }

    private void OnKillSwitchStateChanged(object? sender, bool isEngaged)
    {
        Pc2ScreenProjectionStatus? toPublish = null;
        lock (_gate)
        {
            if (_disposed || !_enabled)
            {
                return;
            }

            if (isEngaged)
            {
                _lastFrameSha256 = null;
                _lastSentPrivacyPaused = false;
                toPublish = SetStatusLocked(new Pc2ScreenProjectionStatus(
                    Enabled: true,
                    State: Pc2ScreenProjectionState.BlockedKillSwitch,
                    Message: "Proiezione schermo bloccata dallo Stop emergenza.",
                    FramesSent: _status.FramesSent,
                    LastFrameUtc: _status.LastFrameUtc));
            }
            else
            {
                toPublish = SetStatusLocked(new Pc2ScreenProjectionStatus(
                    Enabled: true,
                    State: _viewerLeaseActive ? Pc2ScreenProjectionState.Streaming : Pc2ScreenProjectionState.StandbyWaitingViewer,
                    Message: _viewerLeaseActive
                        ? "Proiezione schermo cifrata attiva (solo in RAM)."
                        : "Pronta: in attesa di visualizzazione dalla Dashboard PC2.",
                    FramesSent: _status.FramesSent,
                    LastFrameUtc: _status.LastFrameUtc));
            }
        }

        if (toPublish is not null)
        {
            PublishStatus(toPublish);
        }
    }

    private void StartLoopLocked()
    {
        if (_loopCts is not null)
        {
            return;
        }

        _loopCts = new CancellationTokenSource();
        CancellationToken token = _loopCts.Token;
        _loopTask = Task.Run(() => RunLoopAsync(token), token);
    }

    private void StopLoopLocked()
    {
        CancellationTokenSource? cts = _loopCts;
        _loopCts = null;
        _loopTask = null;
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
            finally
            {
                cts.Dispose();
            }
        }
    }

    private Pc2ScreenProjectionStatus SetStatusLocked(Pc2ScreenProjectionStatus next)
    {
        _status = next;
        return next;
    }

    private void PublishAndSetStatus(Pc2ScreenProjectionStatus next)
    {
        lock (_gate)
        {
            _status = next;
        }

        PublishStatus(next);
    }

    private void PublishStatus(Pc2ScreenProjectionStatus status) =>
        StatusChanged?.Invoke(this, status);

    private static string FormatPrivacyReason(SensitiveReasonKind reason) => reason switch
    {
        SensitiveReasonKind.PasswordField => "Campo password attivo",
        SensitiveReasonKind.MaskedControl => "Campo protetto/mascherato",
        SensitiveReasonKind.PaymentCardField => "Campo pagamento o carta",
        SensitiveReasonKind.OtpOrSecretCodeField => "Codice di sicurezza / OTP",
        SensitiveReasonKind.SensitiveWindowTitle => "Finestra riservata o bancaria",
        SensitiveReasonKind.SensitiveProcess => "Gestore password o app sensibile",
        _ => "Schermata sensibile rilevata"
    };

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _killSwitch.StateChanged -= OnKillSwitchStateChanged;

        Task? taskToAwait;
        lock (_gate)
        {
            taskToAwait = _loopTask;
            StopLoopLocked();
        }

        if (taskToAwait is not null)
        {
            try
            {
                await taskToAwait.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // Ignore shutdown cancellation/timeout.
            }
        }
    }
}
