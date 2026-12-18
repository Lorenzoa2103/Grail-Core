using Grail.Core.AgentLink;
using Grail.Core.Config;
using Grail.Core.Snapshot;

namespace Grail.Core.Sync;

public sealed record UnifiedReportPublishResult(
    bool GitHubAttempted,
    bool GitHubSucceeded,
    bool BackendAttempted,
    bool BackendSucceeded,
    bool MuseSummaryAttempted,
    bool MuseSummarySucceeded,
    int PendingGitHubCount,
    string Message)
{
    public bool HasPartialFailure =>
        (GitHubAttempted && !GitHubSucceeded) ||
        (BackendAttempted && !BackendSucceeded) ||
        (MuseSummaryAttempted && !MuseSummarySucceeded);
}

/// <summary>
/// Unico percorso report: lo stesso snapshot genera una sola volta il report
/// cifrato; backup GitHub, backend/dashboard e riepilogo Muse partono insieme
/// da quell'artefatto. Niente contenuti diversi per destinazione.
/// </summary>
public sealed class UnifiedReportPipelineService
{
    private readonly EncryptedReportSyncService _syncService;
    private readonly AgentLinkBridgeService? _agentLinkService;

    public UnifiedReportPipelineService(
        EncryptedReportSyncService syncService,
        AgentLinkBridgeService? agentLinkService = null)
    {
        _syncService = syncService ?? throw new ArgumentNullException(nameof(syncService));
        _agentLinkService = agentLinkService;
    }

    public async Task<UnifiedReportPublishResult> PublishSnapshotAsync(
        SystemSnapshotService snapshotService,
        string? snapshotId = null,
        string triggerSource = "report",
        bool sendMuseSummary = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshotService);
        var notes = new List<string>();
        bool githubAttempted = false, githubOk = false;
        bool backendAttempted = false, backendOk = false;
        bool summaryAttempted = false, summaryOk = false;
        int pending = 0;

        IReadOnlyList<SnapshotChainEntry> chain = await snapshotService
            .GetChainEntriesAsync(cancellationToken).ConfigureAwait(false);
        SnapshotChainEntry? entry = string.IsNullOrWhiteSpace(snapshotId)
            ? chain.LastOrDefault()
            : chain.FirstOrDefault(e => string.Equals(e.SnapshotId, snapshotId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            return new UnifiedReportPublishResult(false, false, false, false, false, false, 0,
                "Nessun report locale da pubblicare.");
        }

        if (_syncService.GetSettings().Enabled)
        {
            githubAttempted = true;
            try
            {
                SyncUploadOperationResult sync = await _syncService
                    .EnqueueAndSyncSnapshotAsync(snapshotService, entry.SnapshotId, triggerSource, cancellationToken)
                    .ConfigureAwait(false);
                githubOk = sync.IsSuccess;
                pending = sync.PendingCount;
                notes.Add(sync.IsSuccess
                    ? "Backup GitHub inviato."
                    : $"Backup GitHub in attesa ({sync.PendingCount} in coda): {sync.ErrorMessage}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                notes.Add($"Backup GitHub non riuscito: {ex.Message}");
            }
        }
        else
        {
            notes.Add("Backup GitHub non attivo.");
        }

        bool agentLinkActive = _agentLinkService is not null &&
            GuidedSetupHelper.EvaluateAgentLinkStatus(_agentLinkService).State == FeatureHealthState.Active;
        if (agentLinkActive)
        {
            backendAttempted = true;
            try
            {
                BackendReportEncryptionResult encrypted = await _syncService
                    .TryEncryptSnapshotForBackendAsync(snapshotService, entry.SnapshotId, cancellationToken)
                    .ConfigureAwait(false);
                if (encrypted.IsReady && encrypted.Envelope is not null)
                {
                    AgentLinkOperationResult backend = await _agentLinkService!
                        .SendEncryptedReportAsync(encrypted.Envelope, triggerSource, cancellationToken)
                        .ConfigureAwait(false);
                    backendOk = backend.IsSuccess;
                    notes.Add(backend.IsSuccess
                        ? "Report cifrato inviato a backend e dashboard."
                        : $"Invio a backend/dashboard non riuscito: {backend.Message}");
                }
                else
                {
                    notes.Add(encrypted.ErrorCode == "missing_recovery_passphrase"
                        ? "Backend/dashboard: imposta una volta la frase segreta di recupero, poi verrà riusata da sola."
                        : $"Backend/dashboard non pronto: {encrypted.ErrorMessage}");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                notes.Add($"Invio a backend/dashboard non riuscito: {ex.Message}");
            }

            if (sendMuseSummary)
            {
                summaryAttempted = true;
                try
                {
                    SystemSnapshot? snapshot = await snapshotService
                        .LoadSnapshotByIdAsync(entry.SnapshotId, cancellationToken).ConfigureAwait(false);
                    if (snapshot is not null)
                    {
                        AgentLinkOperationResult summary = await _agentLinkService!
                            .SendRedactedSnapshotSummaryAsync(
                                snapshot, entry,
                                severity: snapshot.RecentErrors.Count > 0 ? "warning" : "info",
                                triggerSource: triggerSource,
                                cancellationToken: cancellationToken)
                            .ConfigureAwait(false);
                        summaryOk = summary.IsSuccess;
                        notes.Add(summary.IsSuccess
                            ? "Riepilogo dello stesso report inviato a Muse."
                            : $"Riepilogo a Muse non riuscito: {summary.Message}");
                    }
                    else
                    {
                        notes.Add("Riepilogo a Muse non riuscito: report locale illeggibile.");
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    notes.Add($"Riepilogo a Muse non riuscito: {ex.Message}");
                }
            }
        }
        else
        {
            notes.Add("Collegamento Muse/backend non attivo.");
        }

        return new UnifiedReportPublishResult(
            githubAttempted, githubOk, backendAttempted, backendOk,
            summaryAttempted, summaryOk, pending, string.Join(" ", notes));
    }
}
