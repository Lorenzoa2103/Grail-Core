using Grail.Core.Policy;
using Grail.Core.Security;

namespace Grail.Core.Background;

/// <summary>
/// Supervises local Backend and Frontend child processes with explicit opt-in, crash auto-restart
/// with exponential backoff and circuit breaker, local health probing, Kill Switch integration,
/// clean process-tree shutdown, and metadata-only audit logging.
/// </summary>
public sealed class BackgroundServicesSupervisor : IAsyncDisposable
{
    private readonly BackgroundServicesConfigStore _configStore;
    private readonly IBackgroundProcessLauncher _launcher;
    private readonly IBackgroundLaunchSpecResolver _specResolver;
    private readonly IBackgroundHealthProbe _healthProbe;
    private readonly KillSwitch _killSwitch;
    private readonly SharedKillSwitchState? _sharedKillSwitch;
    private readonly IBackgroundServiceAuditSink? _auditSink;
    private readonly BackgroundSupervisorOptions _options;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<BackgroundServiceKind, ManagedSlot> _slots;

    private BackgroundServicesSettings _settings;
    private CancellationTokenSource? _monitorCts;
    private Task? _monitorTask;
    private bool _disposed;

    public event EventHandler<BackgroundSupervisorSnapshot>? StateChanged;

    public BackgroundServicesSupervisor(
        BackgroundServicesConfigStore configStore,
        IBackgroundProcessLauncher launcher,
        IBackgroundLaunchSpecResolver specResolver,
        IBackgroundHealthProbe healthProbe,
        KillSwitch killSwitch,
        IBackgroundServiceAuditSink? auditSink = null,
        SharedKillSwitchState? sharedKillSwitch = null,
        BackgroundSupervisorOptions? options = null)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _specResolver = specResolver ?? throw new ArgumentNullException(nameof(specResolver));
        _healthProbe = healthProbe ?? throw new ArgumentNullException(nameof(healthProbe));
        _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
        _auditSink = auditSink;
        _sharedKillSwitch = sharedKillSwitch;
        _options = options ?? BackgroundSupervisorOptions.Default;

        _settings = _configStore.LoadSettings();
        _slots = new Dictionary<BackgroundServiceKind, ManagedSlot>
        {
            [BackgroundServiceKind.Backend] = new(BackgroundServiceKind.Backend, _settings.BackendPort, _settings.GetBackendLocalUrl()),
            [BackgroundServiceKind.Frontend] = new(BackgroundServiceKind.Frontend, _settings.FrontendPort, _settings.GetFrontendLocalUrl())
        };

        ApplyInitialSlotStatesLocked();
        _killSwitch.StateChanged += OnKillSwitchStateChanged;
    }

    public BackgroundServicesSettings CurrentSettings => _settings;

    public BackgroundSupervisorSnapshot GetSnapshot()
    {
        lock (_slots)
        {
            return BuildSnapshotLocked();
        }
    }

    public async Task<BackgroundSupervisorSnapshot> ApplySettingsAsync(
        BackgroundServicesSettings newSettings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(newSettings);
        ThrowIfDisposed();

        BackgroundServicesSettings saved = _configStore.SaveSettings(newSettings);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _settings = saved;
            RecordAudit("supervisor", "config_updated", saved.BackendPort, null, null, 0,
                $"Opt-in={(saved.Enabled ? "ON" : "OFF")}, Backend={(saved.BackendEnabled ? saved.BackendPort : 0)}, Frontend={(saved.FrontendEnabled ? saved.FrontendPort : 0)}.");

            await StopAllInternalAsync("config_reconfigure", updateStateToStopped: false, cancellationToken).ConfigureAwait(false);

            lock (_slots)
            {
                _slots[BackgroundServiceKind.Backend].ResetForSettings(saved.BackendPort, saved.GetBackendLocalUrl());
                _slots[BackgroundServiceKind.Frontend].ResetForSettings(saved.FrontendPort, saved.GetFrontendLocalUrl());
                ApplyInitialSlotStatesLocked();
            }

            if (saved.Enabled && !IsKillSwitchEngaged())
            {
                await StartConfiguredServicesLockedAsync(cancellationToken).ConfigureAwait(false);
                EnsureMonitorLoopRunningLocked();
            }
            else if (IsKillSwitchEngaged())
            {
                MarkStoppedByKillSwitchLocked();
            }
        }
        finally
        {
            _gate.Release();
        }

        BackgroundSupervisorSnapshot snapshot = GetSnapshot();
        RaiseStateChanged(snapshot);
        return snapshot;
    }

    public async Task<BackgroundSupervisorSnapshot> StartIfEnabledAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _settings = _configStore.LoadSettings();
            if (!_settings.Enabled)
            {
                lock (_slots)
                {
                    ApplyInitialSlotStatesLocked();
                }

                return GetSnapshot();
            }

            if (IsKillSwitchEngaged())
            {
                MarkStoppedByKillSwitchLocked();
                return GetSnapshot();
            }

            await StartConfiguredServicesLockedAsync(cancellationToken).ConfigureAwait(false);
            EnsureMonitorLoopRunningLocked();
        }
        finally
        {
            _gate.Release();
        }

        BackgroundSupervisorSnapshot snapshot = GetSnapshot();
        RaiseStateChanged(snapshot);
        return snapshot;
    }

    public async Task<BackgroundSupervisorSnapshot> StartAllAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsKillSwitchEngaged())
            {
                MarkStoppedByKillSwitchLocked();
                RecordAudit("supervisor", "kill_switch_blocked", _settings.BackendPort, null, null, 0,
                    "Avvio servizi bloccato dal Kill Switch.");
                return GetSnapshot();
            }

            if (!_settings.Enabled)
            {
                lock (_slots)
                {
                    ApplyInitialSlotStatesLocked();
                }

                return GetSnapshot();
            }

            await StartConfiguredServicesLockedAsync(cancellationToken).ConfigureAwait(false);
            EnsureMonitorLoopRunningLocked();
        }
        finally
        {
            _gate.Release();
        }

        BackgroundSupervisorSnapshot snapshot = GetSnapshot();
        RaiseStateChanged(snapshot);
        return snapshot;
    }

    public async Task<BackgroundSupervisorSnapshot> RestartServiceAsync(
        BackgroundServiceKind kind,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsKillSwitchEngaged())
            {
                MarkStoppedByKillSwitchLocked();
                return GetSnapshot();
            }

            if (!_settings.Enabled || !IsServiceEnabled(kind))
            {
                return GetSnapshot();
            }

            ManagedSlot slot = _slots[kind];
            await StopSlotInternalAsync(slot, "manual_restart", BackgroundServiceState.Stopped, cancellationToken).ConfigureAwait(false);
            slot.ConsecutiveCrashes = 0;
            slot.CrashTimestampsUtc.Clear();
            await StartSlotInternalAsync(slot, isRestart: false, cancellationToken).ConfigureAwait(false);
            EnsureMonitorLoopRunningLocked();
        }
        finally
        {
            _gate.Release();
        }

        BackgroundSupervisorSnapshot snapshot = GetSnapshot();
        RaiseStateChanged(snapshot);
        return snapshot;
    }

    public async Task<BackgroundSupervisorSnapshot> StopAllAsync(
        string reason = "stopped",
        CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return GetSnapshot();
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopMonitorLoopLockedAsync().ConfigureAwait(false);
            await StopAllInternalAsync(reason, updateStateToStopped: true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        BackgroundSupervisorSnapshot snapshot = GetSnapshot();
        RaiseStateChanged(snapshot);
        return snapshot;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _killSwitch.StateChanged -= OnKillSwitchStateChanged;

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopMonitorLoopLockedAsync().ConfigureAwait(false);
            await StopAllInternalAsync("shutdown", updateStateToStopped: true, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    private void OnKillSwitchStateChanged(object? sender, bool engaged)
    {
        if (!engaged || _disposed)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await StopForKillSwitchAsync().ConfigureAwait(false);
            }
            catch
            {
                // Best-effort kill switch enforcement.
            }
        });
    }

    private async Task StopForKillSwitchAsync()
    {
        if (_disposed)
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopMonitorLoopLockedAsync().ConfigureAwait(false);
            foreach (ManagedSlot slot in _slots.Values)
            {
                await StopSlotInternalAsync(slot, "kill_switch_stopped", BackgroundServiceState.StoppedByKillSwitch, CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }

        RaiseStateChanged(GetSnapshot());
    }

    private async Task StartConfiguredServicesLockedAsync(CancellationToken cancellationToken)
    {
        foreach (BackgroundServiceKind kind in new[] { BackgroundServiceKind.Backend, BackgroundServiceKind.Frontend })
        {
            ManagedSlot slot = _slots[kind];
            if (!IsServiceEnabled(kind))
            {
                slot.SetState(BackgroundServiceState.Disabled, "Servizio disattivato.");
                continue;
            }

            if (slot.Handle is { HasExited: false })
            {
                continue;
            }

            slot.ConsecutiveCrashes = 0;
            slot.CrashTimestampsUtc.Clear();
            await StartSlotInternalAsync(slot, isRestart: false, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task StartSlotInternalAsync(ManagedSlot slot, bool isRestart, CancellationToken cancellationToken)
    {
        if (IsKillSwitchEngaged())
        {
            slot.SetState(BackgroundServiceState.StoppedByKillSwitch, "Bloccato dal Kill Switch.");
            return;
        }

        ManagedProcessLaunchSpec? spec = _specResolver.Resolve(slot.Kind, _settings, out string? resolveError);
        if (spec is null)
        {
            string safeReason = SafeSummary(resolveError ?? "Configurazione avvio non disponibile.");
            slot.SetState(BackgroundServiceState.Crashed, safeReason);
            RecordAudit(ServiceName(slot.Kind), "start_failed", slot.Port, null, null, slot.RestartCount, safeReason);
            return;
        }

        try
        {
            spec.ValidateNoSecretsInLaunchSpec();
        }
        catch (InvalidOperationException ex)
        {
            string safeReason = SafeSummary(ex.Message);
            slot.SetState(BackgroundServiceState.Crashed, safeReason);
            RecordAudit(ServiceName(slot.Kind), "start_blocked_secret", slot.Port, null, null, slot.RestartCount, safeReason);
            return;
        }

        slot.IntentionalStop = false;
        slot.SetState(
            isRestart ? BackgroundServiceState.Restarting : BackgroundServiceState.Starting,
            isRestart ? $"Riavvio automatico (#{slot.RestartCount}) su porta {slot.Port}..." : $"Avvio su porta {slot.Port}...");

        IManagedProcessHandle handle;
        try
        {
            handle = _launcher.Start(spec);
        }
        catch (Exception ex)
        {
            string safeReason = SafeSummary($"Errore avvio processo: {ex.GetType().Name}");
            slot.SetState(BackgroundServiceState.Crashed, safeReason);
            RecordAudit(ServiceName(slot.Kind), "start_failed", slot.Port, null, null, slot.RestartCount, safeReason);
            return;
        }

        slot.AttachHandle(handle, () => OnManagedProcessExited(slot.Kind, handle));
        slot.StartedUtc = DateTimeOffset.UtcNow;

        RecordAudit(
            ServiceName(slot.Kind),
            isRestart ? "restarted" : "started",
            slot.Port,
            handle.ProcessId,
            null,
            slot.RestartCount,
            $"Avviato su {slot.LocalUrl}");

        // Quick non-blocking initial probe so fast processes flip to Running promptly.
        bool healthy = await TryProbeHealthSafeAsync(slot, cancellationToken).ConfigureAwait(false);
        if (healthy && slot.Handle == handle && !handle.HasExited && !IsKillSwitchEngaged())
        {
            slot.SetState(BackgroundServiceState.Running, $"Attivo su {slot.LocalUrl}");
            RecordAudit(ServiceName(slot.Kind), "healthy", slot.Port, handle.ProcessId, null, slot.RestartCount, $"Health OK su porta {slot.Port}");
        }
    }

    private void OnManagedProcessExited(BackgroundServiceKind kind, IManagedProcessHandle exitedHandle)
    {
        if (_disposed)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await HandleUnexpectedExitAsync(kind, exitedHandle).ConfigureAwait(false);
            }
            catch
            {
                // Keep supervisor loop resilient.
            }
        });
    }

    private async Task HandleUnexpectedExitAsync(BackgroundServiceKind kind, IManagedProcessHandle exitedHandle)
    {
        if (_disposed)
        {
            return;
        }

        TimeSpan? restartDelay = null;
        CancellationTokenSource? delayCts = null;

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ManagedSlot slot = _slots[kind];
            if (!ReferenceEquals(slot.Handle, exitedHandle))
            {
                return;
            }

            int? exitCode = exitedHandle.ExitCode;
            int pid = exitedHandle.ProcessId;
            slot.DetachHandle(dispose: true);
            slot.LastExitCode = exitCode;

            if (slot.IntentionalStop || !_settings.Enabled || !IsServiceEnabled(kind))
            {
                return;
            }

            if (IsKillSwitchEngaged())
            {
                slot.SetState(BackgroundServiceState.StoppedByKillSwitch, "Fermato dal Kill Switch.");
                RecordAudit(ServiceName(kind), "kill_switch_stopped", slot.Port, pid, exitCode, slot.RestartCount, "Processo terminato per Kill Switch.");
                RaiseStateChanged(GetSnapshot());
                return;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (slot.StartedUtc.HasValue && now - slot.StartedUtc.Value >= _options.StableRunResetDuration)
            {
                slot.ConsecutiveCrashes = 0;
                slot.CrashTimestampsUtc.Clear();
            }

            slot.CrashTimestampsUtc.RemoveAll(ts => now - ts > _options.CrashWindow);
            slot.CrashTimestampsUtc.Add(now);
            slot.ConsecutiveCrashes++;

            RecordAudit(
                ServiceName(kind),
                "crashed",
                slot.Port,
                pid,
                exitCode,
                slot.RestartCount,
                $"Crash rilevato (exit={exitCode?.ToString() ?? "n/a"}, consecutivi={slot.ConsecutiveCrashes}).");

            if (slot.CrashTimestampsUtc.Count > _options.MaxConsecutiveCrashes)
            {
                slot.SetState(
                    BackgroundServiceState.Crashed,
                    $"Troppi crash consecutivi ({_options.MaxConsecutiveCrashes}). Riavvio automatico sospeso.");
                RecordAudit(
                    ServiceName(kind),
                    "circuit_open",
                    slot.Port,
                    pid,
                    exitCode,
                    slot.RestartCount,
                    "Limite riavvii raggiunto: intervento manuale richiesto.");
            }
            else
            {
                slot.RestartCount++;
                double factor = Math.Pow(2, Math.Max(0, slot.ConsecutiveCrashes - 1));
                double delayMs = Math.Min(
                    _options.InitialRestartDelay.TotalMilliseconds * factor,
                    _options.MaxRestartDelay.TotalMilliseconds);
                restartDelay = TimeSpan.FromMilliseconds(Math.Max(10, delayMs));

                slot.CancelPendingRestart();
                delayCts = new CancellationTokenSource();
                slot.PendingRestartCts = delayCts;
                slot.SetState(
                    BackgroundServiceState.Restarting,
                    $"Crash (exit={exitCode?.ToString() ?? "n/a"}). Riavvio #{slot.RestartCount} tra {restartDelay.Value.TotalSeconds:0.#}s...");
                RecordAudit(
                    ServiceName(kind),
                    "restarting",
                    slot.Port,
                    pid,
                    exitCode,
                    slot.RestartCount,
                    $"Riavvio pianificato tra {restartDelay.Value.TotalMilliseconds:0} ms.");
            }
        }
        finally
        {
            _gate.Release();
        }

        RaiseStateChanged(GetSnapshot());

        if (restartDelay is null || delayCts is null)
        {
            return;
        }

        try
        {
            await Task.Delay(restartDelay.Value, delayCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (_disposed)
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ManagedSlot slot = _slots[kind];
            if (slot.IntentionalStop || !_settings.Enabled || !IsServiceEnabled(kind) || IsKillSwitchEngaged())
            {
                return;
            }

            if (slot.Handle is { HasExited: false })
            {
                return;
            }

            await StartSlotInternalAsync(slot, isRestart: true, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        RaiseStateChanged(GetSnapshot());
    }

    private void EnsureMonitorLoopRunningLocked()
    {
        if (_monitorTask is { IsCompleted: false })
        {
            return;
        }

        _monitorCts?.Dispose();
        _monitorCts = new CancellationTokenSource();
        CancellationToken ct = _monitorCts.Token;
        _monitorTask = Task.Run(() => MonitorLoopAsync(ct), ct);
    }

    private async Task StopMonitorLoopLockedAsync()
    {
        CancellationTokenSource? cts = _monitorCts;
        Task? task = _monitorTask;
        _monitorCts = null;
        _monitorTask = null;

        if (cts is not null)
        {
            try
            {
                await cts.CancelAsync().ConfigureAwait(false);
            }
            catch
            {
                // Ignore cancel errors.
            }
        }

        if (task is not null)
        {
            try
            {
                await task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // Ignore timeout/cancellation on shutdown.
            }
        }

        cts?.Dispose();
    }

    private async Task MonitorLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested && !_disposed)
        {
            TimeSpan interval = HasAnyStartingSlot()
                ? _options.StartupProbeInterval
                : _options.HealthPollInterval;

            try
            {
                await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (IsKillSwitchEngaged())
            {
                await StopForKillSwitchAsync().ConfigureAwait(false);
                break;
            }

            bool anyChanged = false;
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                foreach (ManagedSlot slot in _slots.Values)
                {
                    if (slot.Handle is null || slot.Handle.HasExited)
                    {
                        continue;
                    }

                    bool healthy = await TryProbeHealthSafeAsync(slot, cancellationToken).ConfigureAwait(false);
                    if (healthy && slot.State != BackgroundServiceState.Running)
                    {
                        slot.SetState(BackgroundServiceState.Running, $"Attivo su {slot.LocalUrl}");
                        RecordAudit(ServiceName(slot.Kind), "healthy", slot.Port, slot.Handle.ProcessId, null, slot.RestartCount,
                            $"Health OK su porta {slot.Port}");
                        anyChanged = true;
                    }
                    else if (!healthy && slot.State == BackgroundServiceState.Running)
                    {
                        slot.SetState(BackgroundServiceState.Starting, $"Health check in attesa su {slot.LocalUrl}...");
                        anyChanged = true;
                    }
                    else if (!healthy &&
                             slot.State == BackgroundServiceState.Starting &&
                             slot.StartedUtc.HasValue &&
                             DateTimeOffset.UtcNow - slot.StartedUtc.Value > _options.StartupProbeTimeout)
                    {
                        slot.SetState(BackgroundServiceState.Starting, $"Avvio lento su {slot.LocalUrl} (processo attivo)...");
                    }
                }
            }
            finally
            {
                _gate.Release();
            }

            if (anyChanged)
            {
                RaiseStateChanged(GetSnapshot());
            }
        }
    }

    private bool HasAnyStartingSlot()
    {
        lock (_slots)
        {
            return _slots.Values.Any(s => s.State is BackgroundServiceState.Starting or BackgroundServiceState.Restarting);
        }
    }

    private async Task<bool> TryProbeHealthSafeAsync(ManagedSlot slot, CancellationToken cancellationToken)
    {
        Uri probeUri = slot.Kind == BackgroundServiceKind.Backend
            ? new Uri($"{slot.LocalUrl}/health")
            : new Uri($"{slot.LocalUrl}/");

        try
        {
            return await _healthProbe.IsHealthyAsync(probeUri, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    private async Task StopAllInternalAsync(string reason, bool updateStateToStopped, CancellationToken cancellationToken)
    {
        foreach (ManagedSlot slot in _slots.Values)
        {
            BackgroundServiceState targetState = _settings.Enabled && IsServiceEnabled(slot.Kind)
                ? BackgroundServiceState.Stopped
                : BackgroundServiceState.Disabled;
            await StopSlotInternalAsync(slot, reason, updateStateToStopped ? targetState : slot.State, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task StopSlotInternalAsync(
        ManagedSlot slot,
        string reason,
        BackgroundServiceState targetState,
        CancellationToken cancellationToken)
    {
        slot.IntentionalStop = true;
        slot.CancelPendingRestart();

        IManagedProcessHandle? handle = slot.DetachHandle(dispose: false);
        if (handle is not null)
        {
            int pid = handle.ProcessId;
            try
            {
                if (!handle.HasExited)
                {
                    await handle.TerminateTreeAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch
            {
                // Best-effort process tree termination.
            }
            finally
            {
                int? exitCode = handle.HasExited ? handle.ExitCode : null;
                handle.Dispose();
                RecordAudit(
                    ServiceName(slot.Kind),
                    reason,
                    slot.Port,
                    pid,
                    exitCode,
                    slot.RestartCount,
                    $"Processo terminato ({reason}).");
            }
        }

        string summary = targetState switch
        {
            BackgroundServiceState.Disabled => "Disattivato (opt-in).",
            BackgroundServiceState.StoppedByKillSwitch => "Fermato dal Kill Switch.",
            _ => "Fermo."
        };
        slot.SetState(targetState, summary);
    }

    private void ApplyInitialSlotStatesLocked()
    {
        bool ks = IsKillSwitchEngaged();
        foreach (ManagedSlot slot in _slots.Values)
        {
            if (ks)
            {
                slot.SetState(BackgroundServiceState.StoppedByKillSwitch, "Bloccato dal Kill Switch.");
            }
            else if (!_settings.Enabled || !IsServiceEnabled(slot.Kind))
            {
                slot.SetState(BackgroundServiceState.Disabled, "Disattivato (opt-in).");
            }
            else
            {
                slot.SetState(BackgroundServiceState.Stopped, $"Pronto su {slot.LocalUrl}.");
            }
        }
    }

    private void MarkStoppedByKillSwitchLocked()
    {
        lock (_slots)
        {
            foreach (ManagedSlot slot in _slots.Values)
            {
                slot.SetState(BackgroundServiceState.StoppedByKillSwitch, "Fermato dal Kill Switch.");
            }
        }
    }

    private BackgroundSupervisorSnapshot BuildSnapshotLocked() =>
        new(
            OptInEnabled: _settings.Enabled,
            KillSwitchEngaged: IsKillSwitchEngaged(),
            Backend: _slots[BackgroundServiceKind.Backend].ToStatus(),
            Frontend: _slots[BackgroundServiceKind.Frontend].ToStatus());

    private bool IsServiceEnabled(BackgroundServiceKind kind) =>
        kind == BackgroundServiceKind.Backend ? _settings.BackendEnabled : _settings.FrontendEnabled;

    private bool IsKillSwitchEngaged() =>
        _killSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() ?? false);

    private void RaiseStateChanged(BackgroundSupervisorSnapshot snapshot)
    {
        try
        {
            StateChanged?.Invoke(this, snapshot);
        }
        catch
        {
            // UI/listener errors must not break supervision.
        }
    }

    private void RecordAudit(
        string serviceName,
        string eventType,
        int port,
        int? processId,
        int? exitCode,
        int restartCount,
        string summary)
    {
        try
        {
            _auditSink?.AppendBackgroundServiceAuditEntry(
                serviceName,
                eventType,
                port,
                processId,
                exitCode,
                restartCount,
                SafeSummary(summary));
        }
        catch
        {
            // Audit sink failures must not crash the supervisor.
        }
    }

    private static string ServiceName(BackgroundServiceKind kind) =>
        kind == BackgroundServiceKind.Backend ? "backend" : "frontend";

    private static string SafeSummary(string text)
    {
        string redacted = SecretRedactor.Redact(text ?? string.Empty, secret: null).Trim();
        return redacted.Length <= 240 ? redacted : redacted[..240];
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private sealed class ManagedSlot(BackgroundServiceKind kind, int port, string localUrl)
    {
        public BackgroundServiceKind Kind { get; } = kind;
        public int Port { get; private set; } = port;
        public string LocalUrl { get; private set; } = localUrl;
        public BackgroundServiceState State { get; private set; } = BackgroundServiceState.Disabled;
        public string Summary { get; private set; } = "Disattivato (opt-in).";
        public DateTimeOffset? LastTransitionUtc { get; private set; }
        public DateTimeOffset? StartedUtc { get; set; }
        public int RestartCount { get; set; }
        public int ConsecutiveCrashes { get; set; }
        public int? LastExitCode { get; set; }
        public bool IntentionalStop { get; set; }
        public List<DateTimeOffset> CrashTimestampsUtc { get; } = [];
        public IManagedProcessHandle? Handle { get; private set; }
        public CancellationTokenSource? PendingRestartCts { get; set; }

        private EventHandler? _exitHandler;

        public void ResetForSettings(int port, string localUrl)
        {
            Port = port;
            LocalUrl = localUrl;
            RestartCount = 0;
            ConsecutiveCrashes = 0;
            LastExitCode = null;
            CrashTimestampsUtc.Clear();
        }

        public void SetState(BackgroundServiceState state, string summary)
        {
            State = state;
            Summary = summary;
            LastTransitionUtc = DateTimeOffset.UtcNow;
        }

        public void AttachHandle(IManagedProcessHandle handle, Action onExited)
        {
            DetachHandle(dispose: true);
            Handle = handle;
            _exitHandler = (_, _) => onExited();
            handle.Exited += _exitHandler;
        }

        public IManagedProcessHandle? DetachHandle(bool dispose)
        {
            IManagedProcessHandle? current = Handle;
            Handle = null;
            if (current is not null)
            {
                if (_exitHandler is not null)
                {
                    current.Exited -= _exitHandler;
                    _exitHandler = null;
                }

                if (dispose)
                {
                    current.Dispose();
                    return null;
                }
            }

            return current;
        }

        public void CancelPendingRestart()
        {
            CancellationTokenSource? cts = PendingRestartCts;
            PendingRestartCts = null;
            if (cts is not null)
            {
                try
                {
                    cts.Cancel();
                }
                catch
                {
                    // Ignore.
                }

                cts.Dispose();
            }
        }

        public BackgroundServiceStatus ToStatus() =>
            new(
                Service: Kind,
                State: State,
                Port: Port,
                LocalUrl: LocalUrl,
                ProcessId: Handle is { HasExited: false } ? Handle.ProcessId : null,
                RestartCount: RestartCount,
                LastExitCode: LastExitCode,
                LastTransitionUtc: LastTransitionUtc,
                Summary: Summary);
    }
}
