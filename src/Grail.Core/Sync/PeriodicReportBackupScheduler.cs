using Grail.Core.AgentLink;
using Grail.Core.Config;
using Grail.Core.Policy;
using Grail.Core.Snapshot;

namespace Grail.Core.Sync;

public enum PeriodicBackupOutcome
{
    Succeeded,
    SkippedDisabled,
    SkippedNotConfigured,
    BlockedByKillSwitch,
    SnapshotFailed,
    SyncDeferredOrFailed
}

public sealed record PeriodicBackupRunResult(
    PeriodicBackupOutcome Outcome,
    string Message,
    int UploadedCount = 0,
    int PendingCount = 0,
    DateTimeOffset? CompletedUtc = null);

/// <summary>
/// Runs optional periodic snapshot + encrypted GitHub backup on a user-selected interval.
/// Disabled by default (opt-in), respects Kill Switch, and never runs when sync is disabled or incomplete.
/// </summary>
public sealed class PeriodicReportBackupScheduler : IAsyncDisposable
{
    private readonly EncryptedReportSyncService _syncService;
    private readonly SystemSnapshotService _snapshotService;
    private readonly KillSwitch _killSwitch;
    private readonly SharedKillSwitchState? _sharedKillSwitch;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _syncLock = new();
    private AgentLinkBridgeService? _agentLinkService;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private int _runningIntervalHours;
    private bool _disposed;

    public event EventHandler<PeriodicBackupRunResult>? BackupCompleted;

    public PeriodicReportBackupScheduler(
        EncryptedReportSyncService syncService,
        SystemSnapshotService snapshotService,
        KillSwitch killSwitch,
        SharedKillSwitchState? sharedKillSwitch = null,
        TimeProvider? timeProvider = null,
        AgentLinkBridgeService? agentLinkService = null)
    {
        _syncService = syncService ?? throw new ArgumentNullException(nameof(syncService));
        _snapshotService = snapshotService ?? throw new ArgumentNullException(nameof(snapshotService));
        _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
        _sharedKillSwitch = sharedKillSwitch;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _agentLinkService = agentLinkService;
    }

    public bool IsRunning
    {
        get
        {
            lock (_syncLock)
            {
                return _loopTask is not null && !_loopTask.IsCompleted;
            }
        }
    }

    public int RunningIntervalHours
    {
        get
        {
            lock (_syncLock)
            {
                return _runningIntervalHours;
            }
        }
    }

    public void AttachAgentLinkBridge(AgentLinkBridgeService agentLinkService)
    {
        ArgumentNullException.ThrowIfNull(agentLinkService);
        lock (_syncLock)
        {
            _agentLinkService = agentLinkService;
        }
    }

    /// <summary>
    /// Starts, restarts (if interval changed), or stops the periodic backup loop according to current settings.
    /// </summary>
    public void RefreshSchedule()
    {
        ReportSyncSettings settings = _syncService.GetSettings();
        if (!settings.Enabled || !settings.AutoBackupEnabled)
        {
            Stop();
            return;
        }

        int intervalHours = ReportSyncSettings.NormalizeAutoBackupIntervalHours(settings.AutoBackupIntervalHours);

        lock (_syncLock)
        {
            if (_disposed)
            {
                return;
            }

            if (_loopTask is not null && !_loopTask.IsCompleted && _runningIntervalHours == intervalHours)
            {
                return;
            }

            CancelCurrentLoopLocked();
            _cts = new CancellationTokenSource();
            _runningIntervalHours = intervalHours;
            CancellationToken token = _cts.Token;
            _loopTask = Task.Run(() => RunLoopAsync(intervalHours, token), CancellationToken.None);
        }
    }

    public void Stop()
    {
        lock (_syncLock)
        {
            CancelCurrentLoopLocked();
        }
    }

    public async Task<PeriodicBackupRunResult> RunBackupOnceAsync(
        string triggerSource = "auto_backup",
        CancellationToken cancellationToken = default)
    {
        ReportSyncSettings settings = _syncService.GetSettings();
        if (!settings.Enabled || !settings.AutoBackupEnabled)
        {
            return new PeriodicBackupRunResult(
                PeriodicBackupOutcome.SkippedDisabled,
                "Backup automatico disattivato.");
        }

        if (!settings.HasRepositoryTarget || !_syncService.HasGitHubToken() || !_syncService.HasRecoveryKek())
        {
            return new PeriodicBackupRunResult(
                PeriodicBackupOutcome.SkippedNotConfigured,
                "Configurazione GitHub incompleta: inserisci repository, token e frase segreta di recupero.");
        }

        if (_killSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() == true))
        {
            return new PeriodicBackupRunResult(
                PeriodicBackupOutcome.BlockedByKillSwitch,
                "Backup automatico saltato perché lo stop di emergenza è attivo.");
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _killSwitch.Token);
        SnapshotGenerationResult snapshotResult = await _snapshotService
            .CaptureAndSaveAsync(triggerSource: triggerSource, cancellationToken: linkedCts.Token)
            .ConfigureAwait(false);

        if (!snapshotResult.IsSuccess)
        {
            var snapFailed = new PeriodicBackupRunResult(
                PeriodicBackupOutcome.SnapshotFailed,
                snapshotResult.ErrorMessage ?? "Impossibile creare il report dello stato del PC.",
                CompletedUtc: _timeProvider.GetUtcNow());
            BackupCompleted?.Invoke(this, snapFailed);
            return snapFailed;
        }

        SyncUploadOperationResult syncResult = await _syncService
            .EnqueueAndSyncSnapshotAsync(
                _snapshotService,
                snapshotId: snapshotResult.SnapshotId,
                triggerSource: triggerSource,
                cancellationToken: linkedCts.Token)
            .ConfigureAwait(false);

        AgentLinkBridgeService? agentLink;
        lock (_syncLock)
        {
            agentLink = _agentLinkService;
        }

        if (agentLink is not null &&
            GuidedSetupHelper.EvaluateAgentLinkStatus(agentLink).State == FeatureHealthState.Active)
        {
            try
            {
                BackendReportEncryptionResult encrypted = await _syncService
                    .TryEncryptSnapshotForBackendAsync(_snapshotService, snapshotResult.SnapshotId, linkedCts.Token)
                    .ConfigureAwait(false);
                if (encrypted.IsReady && encrypted.Envelope is not null)
                {
                    await agentLink
                        .SendEncryptedReportAsync(encrypted.Envelope, triggerSource, linkedCts.Token)
                        .ConfigureAwait(false);
                }
            }
            catch
            {
                // Best-effort dashboard upload; GitHub sync outcome remains authoritative for backup scheduler.
            }
        }

        PeriodicBackupRunResult outcome = syncResult.IsSuccess
            ? new PeriodicBackupRunResult(
                PeriodicBackupOutcome.Succeeded,
                $"Backup automatico completato ({syncResult.UploadedCount} report inviati).",
                UploadedCount: syncResult.UploadedCount,
                PendingCount: syncResult.PendingCount,
                CompletedUtc: _timeProvider.GetUtcNow())
            : new PeriodicBackupRunResult(
                PeriodicBackupOutcome.SyncDeferredOrFailed,
                syncResult.ErrorMessage ?? $"Backup in attesa ({syncResult.PendingCount} in coda).",
                UploadedCount: syncResult.UploadedCount,
                PendingCount: syncResult.PendingCount,
                CompletedUtc: _timeProvider.GetUtcNow());

        BackupCompleted?.Invoke(this, outcome);
        return outcome;
    }

    private async Task RunLoopAsync(int intervalHours, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(intervalHours), _timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await RunBackupOnceAsync("auto_backup", cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    // Periodic backup errors must never crash the desktop host.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown or reschedule.
        }
    }

    private void CancelCurrentLoopLocked()
    {
        if (_cts is not null)
        {
            try
            {
                _cts.Cancel();
            }
            catch
            {
                // Ignore cancellation race.
            }

            _cts.Dispose();
            _cts = null;
        }

        _runningIntervalHours = 0;
    }

    public async ValueTask DisposeAsync()
    {
        Task? pendingLoop;
        lock (_syncLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CancelCurrentLoopLocked();
            pendingLoop = _loopTask;
        }

        if (pendingLoop is not null)
        {
            try
            {
                await pendingLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // Ignore shutdown timeout.
            }
        }
    }
}

