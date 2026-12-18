using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Grail.Core.FileNavigation;
using Grail.Core.Memory;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Tools;

namespace Grail.Core.Autonomy;

/// <summary>
/// Coordinates Task 37 Safe Autonomy capabilities:
/// 1) Time-bounded, scope-limited authorization leases (never permanent, never beyond irreversible actions).
/// 2) Path-scoped folder access rules (default: ReadOnly).
/// 3) Away mode & delegated task queue (blocks sends/payments/deletions; collects return summary).
/// 4) Conversational configuration (deterministic zero-LLM, preview + confirmation, never secrets in chat).
/// 5) Self-diagnostics & guided step-by-step repair (never silent risky repairs).
/// </summary>
public sealed partial class SafeAutonomyService(
    AutonomyStore store,
    FileNavigationConfigStore fileConfigStore,
    KillSwitch killSwitch,
    SharedKillSwitchState? sharedKillSwitch = null,
    FileNavigationPathGuard? pathGuard = null,
    IAutonomyAuditSink? auditSink = null,
    TimeProvider? timeProvider = null,
    Func<IEnumerable<string?>>? extraSecretsProvider = null,
    Func<string, string?>? specialFolderResolver = null) : ISafeAutonomyPolicyHook
{
    private readonly AutonomyStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly FileNavigationConfigStore _fileConfigStore = fileConfigStore ?? throw new ArgumentNullException(nameof(fileConfigStore));
    private readonly KillSwitch _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
    private readonly SharedKillSwitchState? _sharedKillSwitch = sharedKillSwitch;
    private readonly FileNavigationPathGuard _pathGuard = pathGuard ?? new FileNavigationPathGuard(specialFolderResolver);
    private readonly IAutonomyAuditSink? _auditSink = auditSink;
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly Func<IEnumerable<string?>>? _extraSecretsProvider = extraSecretsProvider;
    private readonly Func<string, string?> _specialFolderResolver = specialFolderResolver ?? ResolveDefaultAlias;

    private readonly object _proposalSync = new();
    private readonly Dictionary<string, PendingConfigProposal> _pendingProposals = new(StringComparer.Ordinal);
    private readonly StringComparison _pathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private Func<bool, bool>? _setObserverEnabled;
    private Func<bool, DateTimeOffset?, bool>? _setSilenceUntil;
    private Func<string, bool>? _addAllowedFolder;
    private Func<CancellationToken, Task<DiagnosticsSnapshotInput>>? _diagnosticsProbe;

    public event EventHandler? StateChanged;

    public DateTimeOffset UtcNow => _time.GetUtcNow();

    public void AttachHandlers(
        Func<bool, bool>? setObserverEnabled = null,
        Func<bool, DateTimeOffset?, bool>? setSilenceUntil = null,
        Func<string, bool>? addAllowedFolder = null,
        Func<CancellationToken, Task<DiagnosticsSnapshotInput>>? diagnosticsProbe = null)
    {
        if (setObserverEnabled is not null) _setObserverEnabled = setObserverEnabled;
        if (setSilenceUntil is not null) _setSilenceUntil = setSilenceUntil;
        if (addAllowedFolder is not null) _addAllowedFolder = addAllowedFolder;
        if (diagnosticsProbe is not null) _diagnosticsProbe = diagnosticsProbe;
    }

    // -------------------------------------------------------------------------
    // 1. Time-bounded Authorization Leases
    // -------------------------------------------------------------------------

    public IReadOnlyList<AuthorizationLease> GetLeases(bool includeInactive = false)
    {
        DateTimeOffset now = UtcNow;
        List<AuthorizationLease> all = _store.LoadLeases();
        if (includeInactive)
        {
            return all.OrderByDescending(l => l.CreatedUtc).ToList();
        }

        return all
            .Where(l => l.IsActiveAt(now))
            .OrderBy(l => l.ExpiresUtc)
            .ToList();
    }

    public LeaseOperationResult GrantLease(
        LeaseScopeKind scopeKind,
        string scopeTarget,
        int durationMinutes,
        string? reason = null,
        string grantedBy = "ui")
    {
        if (IsKillSwitchEngaged())
        {
            Audit("lease", "grant", "BlockedKillSwitch", null, "KillSwitchActive");
            return new LeaseOperationResult(false, null, "Impossibile concedere permessi: Stop emergenza attivo.");
        }

        string cleanReason = (reason ?? string.Empty).Trim();
        if (cleanReason.Length > AutonomyDefaults.MaxLeaseReasonChars)
        {
            cleanReason = cleanReason[..AutonomyDefaults.MaxLeaseReasonChars];
        }

        if (ContainsSecret(cleanReason) || ContainsSecret(scopeTarget))
        {
            Audit("lease", "grant", "BlockedSecret", null, "SecretDetected");
            return new LeaseOperationResult(false, null, "Per sicurezza non inserire segreti, chiavi o password nei permessi.");
        }

        int clampedMinutes = Math.Clamp(durationMinutes, AutonomyDefaults.MinLeaseMinutes, AutonomyDefaults.MaxLeaseMinutes);
        string normalizedTarget;
        string displayLabel;

        if (scopeKind == LeaseScopeKind.FolderReversibleWrite)
        {
            string? resolved = ResolveFolderCandidate(scopeTarget);
            string? normErr = null;
            if (resolved is null || !FileNavigationConfigStore.TryNormalizeFolderCandidate(resolved, out normalizedTarget, out normErr))
            {
                return new LeaseOperationResult(false, null, normErr ?? "Cartella non valida o non consentita.");
            }

            if (FileNavigationPathGuard.IsSensitivePathOrName(normalizedTarget))
            {
                return new LeaseOperationResult(false, null, "Questa cartella è protetta e non può ricevere permessi temporanei.");
            }

            FileNavigationSettings fileSettings = _fileConfigStore.Load();
            if (!fileSettings.AllowAllFolders &&
                !fileSettings.AllowedFolders.Any(a => IsSameOrChildPath(normalizedTarget, NormalizePath(a))))
            {
                return new LeaseOperationResult(false, null, "Puoi concedere permessi solo a cartelle già presenti tra le cartelle autorizzate.");
            }

            displayLabel = Path.GetFileName(normalizedTarget);
            if (string.IsNullOrWhiteSpace(displayLabel))
            {
                displayLabel = normalizedTarget;
            }
        }
        else
        {
            normalizedTarget = (scopeTarget ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(normalizedTarget) ||
                AutonomyDefaults.ForbiddenAutonomousTools.Contains(normalizedTarget) ||
                normalizedTarget.StartsWith("elevated_", StringComparison.OrdinalIgnoreCase))
            {
                return new LeaseOperationResult(false, null, "Questo strumento non può ricevere permessi temporanei automatici.");
            }

            if (!AutonomyDefaults.ReversibleFileWriteTools.Contains(normalizedTarget))
            {
                return new LeaseOperationResult(false, null, "I permessi temporanei automatici coprono solo scritture reversibili.");
            }

            displayLabel = normalizedTarget;
        }

        DateTimeOffset now = UtcNow;
        List<AuthorizationLease> leases = _store.LoadLeases();
        int activeCount = leases.Count(l => l.IsActiveAt(now));
        if (activeCount >= AutonomyDefaults.MaxActiveLeases)
        {
            return new LeaseOperationResult(false, null, $"Hai raggiunto il limite di {AutonomyDefaults.MaxActiveLeases} permessi attivi. Revocane qualcuno prima di aggiungerne altri.");
        }

        var lease = new AuthorizationLease(
            Id: "lease_" + Guid.NewGuid().ToString("N")[..10],
            ScopeKind: scopeKind,
            ScopeTarget: normalizedTarget,
            ScopeDisplayLabel: displayLabel,
            Reason: string.IsNullOrWhiteSpace(cleanReason) ? "Permesso temporaneo richiesto dall'utente" : cleanReason,
            GrantedBy: string.IsNullOrWhiteSpace(grantedBy) ? "ui" : grantedBy.Trim(),
            CreatedUtc: now,
            ExpiresUtc: now.AddMinutes(clampedMinutes));

        leases.Add(lease);
        TrimInactiveLeases(leases, now);
        _store.SaveLeases(leases);

        Audit("lease", "grant", "Granted", HashTarget(normalizedTarget), $"{scopeKind}:{clampedMinutes}m:{lease.GrantedBy}");
        RaiseStateChanged();

        string durationNote = clampedMinutes != durationMinutes
            ? $" (durata limitata a {clampedMinutes} minuti per sicurezza)"
            : string.Empty;
        string readOnlyNote = scopeKind == LeaseScopeKind.FolderReversibleWrite &&
                              GetFolderAccessLevel(normalizedTarget) == FolderAccessLevel.ReadOnly
            ? " Nota: la cartella è ancora in Sola lettura; per scrivere imposta almeno 'Scrittura con conferma' in Impostazioni → 13. Autonomia sicura."
            : string.Empty;
        return new LeaseOperationResult(
            true,
            lease,
            $"Permesso temporaneo concesso su '{displayLabel}' per {FormatDuration(clampedMinutes)}{durationNote}.{readOnlyNote}");
    }

    public bool RevokeLease(string leaseId, string? reason = null)
    {
        if (string.IsNullOrWhiteSpace(leaseId))
        {
            return false;
        }

        DateTimeOffset now = UtcNow;
        List<AuthorizationLease> leases = _store.LoadLeases();
        int idx = leases.FindIndex(l => string.Equals(l.Id, leaseId.Trim(), StringComparison.Ordinal));
        if (idx < 0 || leases[idx].RevokedUtc is not null)
        {
            return false;
        }

        AuthorizationLease current = leases[idx];
        leases[idx] = current with
        {
            RevokedUtc = now,
            RevokedReason = string.IsNullOrWhiteSpace(reason) ? "Revocato dall'utente" : reason.Trim()
        };
        _store.SaveLeases(leases);

        Audit("lease", "revoke", "Revoked", HashTarget(current.ScopeTarget), current.ScopeKind.ToString());
        RaiseStateChanged();
        return true;
    }

    public int RevokeAllActiveLeases(string? reason = null)
    {
        DateTimeOffset now = UtcNow;
        List<AuthorizationLease> leases = _store.LoadLeases();
        int count = 0;
        string cleanReason = string.IsNullOrWhiteSpace(reason) ? "Revoca globale utente" : reason.Trim();

        for (int i = 0; i < leases.Count; i++)
        {
            if (leases[i].IsActiveAt(now))
            {
                leases[i] = leases[i] with { RevokedUtc = now, RevokedReason = cleanReason };
                count++;
            }
        }

        if (count > 0)
        {
            _store.SaveLeases(leases);
            Audit("lease", "revoke_all", "Revoked", null, $"count={count}");
            RaiseStateChanged();
        }

        return count;
    }

    // -------------------------------------------------------------------------
    // 2. Path-Scoped Folder Access Rules (Default: ReadOnly)
    // -------------------------------------------------------------------------

    public FolderAccessLevel GetFolderAccessLevel(string pathOrFolder)
    {
        if (string.IsNullOrWhiteSpace(pathOrFolder))
        {
            return FolderAccessLevel.ReadOnly;
        }

        string normalized;
        try
        {
            normalized = NormalizePath(pathOrFolder);
        }
        catch
        {
            return FolderAccessLevel.ReadOnly;
        }

        List<FolderAccessRule> rules = _store.LoadFolderRules();
        FolderAccessRule? best = null;
        foreach (FolderAccessRule rule in rules)
        {
            string ruleNorm;
            try
            {
                ruleNorm = NormalizePath(rule.FolderPath);
            }
            catch
            {
                continue;
            }

            if (IsSameOrChildPath(normalized, ruleNorm))
            {
                if (best is null || ruleNorm.Length > NormalizePath(best.FolderPath).Length)
                {
                    best = rule;
                }
            }
        }

        return best?.Level ?? FolderAccessLevel.ReadOnly;
    }

    public IReadOnlyList<FolderRuleView> GetAllFolderRules()
    {
        IReadOnlyList<string> allowed = _fileConfigStore.Load().AllowedFolders;
        var result = new List<FolderRuleView>(allowed.Count);
        foreach (string folder in allowed)
        {
            string norm = NormalizePath(folder);
            string display = Path.GetFileName(norm);
            if (string.IsNullOrWhiteSpace(display))
            {
                display = norm;
            }

            result.Add(new FolderRuleView(
                FolderPath: norm,
                DisplayName: display,
                Level: GetFolderAccessLevel(norm),
                ExistsOnDisk: Directory.Exists(norm)));
        }

        return result;
    }

    public bool SetFolderAccessLevel(string folderPath, FolderAccessLevel level, out string message)
    {
        if (IsKillSwitchEngaged())
        {
            message = "Impossibile modificare le regole: Stop emergenza attivo.";
            return false;
        }

        if (!FileNavigationConfigStore.TryNormalizeFolderCandidate(folderPath, out string normalized, out string? err))
        {
            message = err ?? "Percorso cartella non valido.";
            return false;
        }

        if (FileNavigationPathGuard.IsSensitivePathOrName(normalized))
        {
            message = "Questa cartella è protetta e non può essere modificata.";
            return false;
        }

        IReadOnlyList<string> allowed = _fileConfigStore.Load().AllowedFolders;
        if (!allowed.Any(a => string.Equals(NormalizePath(a), normalized, _pathComparison)))
        {
            message = "La cartella deve essere prima aggiunta tra le cartelle autorizzate.";
            return false;
        }

        DateTimeOffset now = UtcNow;
        List<FolderAccessRule> rules = _store.LoadFolderRules();
        rules.RemoveAll(r => string.Equals(NormalizePath(r.FolderPath), normalized, _pathComparison));
        rules.Add(new FolderAccessRule(normalized, level, now));
        _store.SaveFolderRules(rules);

        Audit("folder_rule", "set", "Updated", HashTarget(normalized), level.ToString());
        RaiseStateChanged();

        string label = FormatFolderLevel(level);
        message = $"Regola salvata: '{Path.GetFileName(normalized)}' → {label}.";
        return true;
    }

    public bool CanWriteToPath(string canonicalPath) =>
        GetFolderAccessLevel(canonicalPath) != FolderAccessLevel.ReadOnly;

    // -------------------------------------------------------------------------
    // Policy Hook (ISafeAutonomyPolicyHook)
    // -------------------------------------------------------------------------

    public AutonomyDecisionResult EvaluateTool(
        string toolName,
        IAgentTool tool,
        JsonElement arguments,
        bool isAwayExecution)
    {
        ToolRiskLevel risk = tool.Definition.RiskLevel;
        string canonicalToolName = tool.Definition.Name;

        // Never override ReadOnly (PolicyEngine already allows it).
        if (risk == ToolRiskLevel.ReadOnly)
        {
            return AutonomyDecisionResult.None;
        }

        // Never override DestructiveOrAdmin; explicitly block in away mode.
        if (risk == ToolRiskLevel.DestructiveOrAdmin)
        {
            if (isAwayExecution)
            {
                return new AutonomyDecisionResult(
                    AutonomyPolicyAction.Deny,
                    "AwayModeDestructiveBlocked",
                    "Azione distruttiva o amministrativa vietata in modalità assenza.");
            }

            return AutonomyDecisionResult.None;
        }

        bool isForbiddenAutonomous = AutonomyDefaults.ForbiddenAutonomousTools.Contains(canonicalToolName) ||
                                     canonicalToolName.StartsWith("elevated_", StringComparison.OrdinalIgnoreCase);

        if (isAwayExecution && isForbiddenAutonomous)
        {
            return new AutonomyDecisionResult(
                AutonomyPolicyAction.Deny,
                "AwayModeForbiddenAction",
                "Azione vietata in modalità assenza (niente invii, pagamenti, eliminazioni o modifiche di sistema).");
        }

        // Path-scoped evaluation for file-modifying tools.
        if (tool is IFileModifyingTool fileTool)
        {
            IReadOnlyList<string> rawTargets = fileTool.GetTargetFilePaths(arguments);
            if (rawTargets.Count == 0)
            {
                return AutonomyDecisionResult.None;
            }

            FileNavigationSettings fileSettings = _fileConfigStore.Load();
            var canonicalTargets = new List<string>(rawTargets.Count);
            foreach (string raw in rawTargets)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                FilePathValidationResult check = _pathGuard.ValidatePath(fileSettings, raw, requireExisting: false);
                if (!check.IsValid || string.IsNullOrEmpty(check.CanonicalPath))
                {
                    // Let the tool's own guard handle invalid/unauthorized paths.
                    return AutonomyDecisionResult.None;
                }

                canonicalTargets.Add(check.CanonicalPath);
            }

            if (canonicalTargets.Count == 0)
            {
                return AutonomyDecisionResult.None;
            }

            bool allFree = true;
            foreach (string target in canonicalTargets)
            {
                FolderAccessLevel level = GetFolderAccessLevel(target);
                if (level == FolderAccessLevel.ReadOnly)
                {
                    Audit("folder_rule", "enforce", "DeniedReadOnly", HashTarget(target), canonicalToolName);
                    return new AutonomyDecisionResult(
                        AutonomyPolicyAction.Deny,
                        "FolderRuleReadOnly",
                        "La cartella è impostata in sola lettura. Cambia la regola in Impostazioni → 13. Autonomia sicura.");
                }

                if (level != FolderAccessLevel.ReversibleWriteFree)
                {
                    allFree = false;
                }
            }

            // Deletions (delete_file) are never auto-approved without confirmation.
            if (isForbiddenAutonomous || !AutonomyDefaults.ReversibleFileWriteTools.Contains(canonicalToolName))
            {
                return AutonomyDecisionResult.None;
            }

            if (allFree)
            {
                Audit("folder_rule", "enforce", "AutoAllowedFree", null, canonicalToolName);
                return new AutonomyDecisionResult(AutonomyPolicyAction.AutoAllow, "FolderRuleReversibleWriteFree");
            }

            DateTimeOffset now = UtcNow;
            List<AuthorizationLease> activeLeases = _store.LoadLeases().Where(l => l.IsActiveAt(now)).ToList();
            bool allCoveredByLease = canonicalTargets.All(target =>
                activeLeases.Any(l =>
                    (l.ScopeKind == LeaseScopeKind.FolderReversibleWrite && IsSameOrChildPath(target, NormalizePath(l.ScopeTarget))) ||
                    (l.ScopeKind == LeaseScopeKind.ToolReversibleWrite && string.Equals(l.ScopeTarget, canonicalToolName, StringComparison.Ordinal))));

            if (allCoveredByLease)
            {
                Audit("lease", "enforce", "AutoAllowedLease", null, canonicalToolName);
                return new AutonomyDecisionResult(AutonomyPolicyAction.AutoAllow, "ActiveAuthorizationLease");
            }

            return AutonomyDecisionResult.None;
        }

        // Non-file ReversibleWrite tools: only auto-allow if strictly in active ToolReversibleWrite lease.
        if (!isForbiddenAutonomous && AutonomyDefaults.ReversibleFileWriteTools.Contains(canonicalToolName))
        {
            DateTimeOffset now = UtcNow;
            bool covered = _store.LoadLeases().Any(l =>
                l.IsActiveAt(now) &&
                l.ScopeKind == LeaseScopeKind.ToolReversibleWrite &&
                string.Equals(l.ScopeTarget, canonicalToolName, StringComparison.Ordinal));
            if (covered)
            {
                Audit("lease", "enforce", "AutoAllowedLease", null, canonicalToolName);
                return new AutonomyDecisionResult(AutonomyPolicyAction.AutoAllow, "ActiveAuthorizationLease");
            }
        }

        return AutonomyDecisionResult.None;
    }

    // -------------------------------------------------------------------------
    // 3. Away Mode & Delegated Task Queue
    // -------------------------------------------------------------------------

    public AwayModeState GetAwayState() => _store.LoadAwayQueue().State;

    public AwayModeState SetAwayMode(bool isAway)
    {
        DateTimeOffset now = UtcNow;
        var (state, tasks) = _store.LoadAwayQueue();
        AwayModeState updated = isAway
            ? new AwayModeState(true, now, state.DisabledUtc)
            : new AwayModeState(false, state.EnabledUtc, now);
        _store.SaveAwayQueue(updated, tasks);

        Audit("away", isAway ? "enable" : "disable", "Updated", null, $"pending={tasks.Count(t => t.Status == AwayTaskStatus.Pending)}");
        RaiseStateChanged();
        return updated;
    }

    public IReadOnlyList<AwayTaskItem> GetAwayTasks(bool includeCompleted = true)
    {
        List<AwayTaskItem> tasks = _store.LoadAwayQueue().Tasks;
        if (!includeCompleted)
        {
            tasks = tasks.Where(t => t.Status is AwayTaskStatus.Pending or AwayTaskStatus.Running or AwayTaskStatus.PendingConfirmation).ToList();
        }

        return tasks.OrderByDescending(t => t.CreatedUtc).ToList();
    }

    public AwayTaskOperationResult EnqueueAwayTask(
        string title,
        string instruction,
        string? requestedToolName = null,
        string? targetPath = null,
        DateTimeOffset? scheduledForUtc = null)
    {
        string cleanTitle = (title ?? string.Empty).Trim();
        string cleanInstruction = (instruction ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(cleanTitle) && string.IsNullOrWhiteSpace(cleanInstruction))
        {
            return new AwayTaskOperationResult(false, null, "Inserisci un titolo o una descrizione per l'attività.");
        }

        if (string.IsNullOrWhiteSpace(cleanTitle))
        {
            cleanTitle = cleanInstruction.Length <= 60 ? cleanInstruction : cleanInstruction[..60] + "…";
        }

        if (cleanTitle.Length > AutonomyDefaults.MaxAwayTitleChars)
        {
            cleanTitle = cleanTitle[..AutonomyDefaults.MaxAwayTitleChars];
        }

        if (cleanInstruction.Length > AutonomyDefaults.MaxAwayInstructionChars)
        {
            cleanInstruction = cleanInstruction[..AutonomyDefaults.MaxAwayInstructionChars];
        }

        if (ContainsSecret(cleanTitle) || ContainsSecret(cleanInstruction) || ContainsSecret(targetPath))
        {
            Audit("away", "enqueue", "BlockedSecret", null, "SecretDetected");
            return new AwayTaskOperationResult(false, null, "Per sicurezza non inserire segreti, chiavi o password nelle attività in assenza.");
        }

        var (state, tasks) = _store.LoadAwayQueue();
        if (tasks.Count >= AutonomyDefaults.MaxAwayTasks)
        {
            return new AwayTaskOperationResult(false, null, $"Coda assenza piena (massimo {AutonomyDefaults.MaxAwayTasks} attività). Pulisci quelle completate.");
        }

        string? cleanTool = string.IsNullOrWhiteSpace(requestedToolName) ? null : requestedToolName.Trim();
        string? cleanTarget = string.IsNullOrWhiteSpace(targetPath) ? null : targetPath.Trim();

        bool forbidden = IsAwayForbiddenRequest(cleanTitle, cleanInstruction, cleanTool, out string? forbiddenReason);
        DateTimeOffset now = UtcNow;
        var item = new AwayTaskItem(
            Id: "away_" + Guid.NewGuid().ToString("N")[..10],
            Title: cleanTitle,
            Instruction: cleanInstruction,
            RequestedToolName: cleanTool,
            TargetPath: cleanTarget,
            CreatedUtc: now,
            UpdatedUtc: now,
            Status: forbidden ? AwayTaskStatus.Blocked : AwayTaskStatus.Pending,
            ResultSummary: forbidden ? "Bloccata prima dell'esecuzione." : null,
            BlockReason: forbiddenReason,
            ScheduledForUtc: scheduledForUtc);

        tasks.Add(item);
        _store.SaveAwayQueue(state, tasks);

        Audit("away", "enqueue", forbidden ? "BlockedForbidden" : "Queued", null, cleanTool ?? "general");
        RaiseStateChanged();

        return new AwayTaskOperationResult(
            true,
            item,
            forbidden
                ? $"Attività registrata come bloccata: {forbiddenReason}"
                : "Attività aggiunta alla coda assenza.");
    }

    public bool CancelAwayTask(string taskId)
    {
        if (string.IsNullOrWhiteSpace(taskId))
        {
            return false;
        }

        var (state, tasks) = _store.LoadAwayQueue();
        int idx = tasks.FindIndex(t => string.Equals(t.Id, taskId.Trim(), StringComparison.Ordinal));
        if (idx < 0)
        {
            return false;
        }

        tasks[idx] = tasks[idx] with
        {
            Status = AwayTaskStatus.Cancelled,
            UpdatedUtc = UtcNow,
            ResultSummary = "Annullata dall'utente."
        };
        _store.SaveAwayQueue(state, tasks);
        Audit("away", "cancel", "Cancelled", null, "user");
        RaiseStateChanged();
        return true;
    }

    public int ClearCompletedAwayTasks()
    {
        var (state, tasks) = _store.LoadAwayQueue();
        int removed = tasks.RemoveAll(t => t.Status is AwayTaskStatus.Completed or AwayTaskStatus.Cancelled or AwayTaskStatus.Blocked or AwayTaskStatus.Failed);
        if (removed > 0)
        {
            _store.SaveAwayQueue(state, tasks);
            Audit("away", "clear", "Cleared", null, $"removed={removed}");
            RaiseStateChanged();
        }

        return removed;
    }

    public async Task<AwayReturnSummary> ProcessAwayQueueAsync(
        Func<AwayTaskItem, CancellationToken, Task<AwayTaskExecutionOutcome>>? executor = null,
        CancellationToken cancellationToken = default)
    {
        var (state, tasks) = _store.LoadAwayQueue();
        bool changed = false;

        for (int i = 0; i < tasks.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AwayTaskItem item = tasks[i];
            if (item.Status != AwayTaskStatus.Pending)
            {
                continue;
            }

            DateTimeOffset now = UtcNow;
            if (IsKillSwitchEngaged())
            {
                tasks[i] = item with
                {
                    Status = AwayTaskStatus.Blocked,
                    UpdatedUtc = now,
                    BlockReason = "Stop emergenza attivo.",
                    ResultSummary = "Non eseguita per Stop emergenza."
                };
                changed = true;
                break;
            }

            if (IsAwayForbiddenRequest(item.Title, item.Instruction, item.RequestedToolName, out string? forbiddenReason))
            {
                tasks[i] = item with
                {
                    Status = AwayTaskStatus.Blocked,
                    UpdatedUtc = now,
                    BlockReason = forbiddenReason,
                    ResultSummary = "Bloccata: azione vietata in assenza."
                };
                changed = true;
                continue;
            }

            // If task targets a specific file write tool, verify folder rule + lease before invoking executor.
            if (!string.IsNullOrWhiteSpace(item.RequestedToolName) &&
                AutonomyDefaults.ReversibleFileWriteTools.Contains(item.RequestedToolName) &&
                !string.IsNullOrWhiteSpace(item.TargetPath))
            {
                FileNavigationSettings fileSettings = _fileConfigStore.Load();
                FilePathValidationResult check = _pathGuard.ValidatePath(fileSettings, item.TargetPath, requireExisting: false);
                if (!check.IsValid || string.IsNullOrEmpty(check.CanonicalPath))
                {
                    tasks[i] = item with
                    {
                        Status = AwayTaskStatus.Blocked,
                        UpdatedUtc = now,
                        BlockReason = check.ErrorMessage ?? "Percorso non autorizzato.",
                        ResultSummary = "Bloccata: cartella non autorizzata."
                    };
                    changed = true;
                    continue;
                }

                FolderAccessLevel level = GetFolderAccessLevel(check.CanonicalPath);
                if (level == FolderAccessLevel.ReadOnly)
                {
                    tasks[i] = item with
                    {
                        Status = AwayTaskStatus.Blocked,
                        UpdatedUtc = now,
                        BlockReason = "La cartella è impostata in sola lettura.",
                        ResultSummary = "Bloccata: cartella in sola lettura."
                    };
                    changed = true;
                    continue;
                }

                bool hasLease = level == FolderAccessLevel.ReversibleWriteFree ||
                    _store.LoadLeases().Any(l =>
                        l.IsActiveAt(now) &&
                        ((l.ScopeKind == LeaseScopeKind.FolderReversibleWrite && IsSameOrChildPath(check.CanonicalPath, NormalizePath(l.ScopeTarget))) ||
                         (l.ScopeKind == LeaseScopeKind.ToolReversibleWrite && string.Equals(l.ScopeTarget, item.RequestedToolName, StringComparison.Ordinal))));

                if (!hasLease)
                {
                    tasks[i] = item with
                    {
                        Status = AwayTaskStatus.PendingConfirmation,
                        UpdatedUtc = now,
                        BlockReason = "Richiede la tua conferma al ritorno (nessun permesso temporaneo attivo).",
                        ResultSummary = "In attesa di conferma."
                    };
                    changed = true;
                    continue;
                }
            }

            if (executor is null)
            {
                tasks[i] = item with
                {
                    Status = AwayTaskStatus.PendingConfirmation,
                    UpdatedUtc = now,
                    BlockReason = "In attesa della tua conferma al ritorno.",
                    ResultSummary = "Messa in attesa per revisione manuale."
                };
                changed = true;
                continue;
            }

            try
            {
                tasks[i] = item with { Status = AwayTaskStatus.Running, UpdatedUtc = now };
                AwayTaskExecutionOutcome outcome = await executor(tasks[i], cancellationToken).ConfigureAwait(false);
                string safeSummary = ToolOutputSanitizer.Sanitize(outcome.Summary, activeApiKey: null, maxChars: 240).Text;
                tasks[i] = item with
                {
                    Status = outcome.Status,
                    UpdatedUtc = UtcNow,
                    ResultSummary = safeSummary,
                    BlockReason = outcome.BlockReason
                };
                changed = true;
            }
            catch (OperationCanceledException)
            {
                tasks[i] = item with { Status = AwayTaskStatus.Pending, UpdatedUtc = UtcNow };
                changed = true;
                throw;
            }
            catch (Exception ex)
            {
                tasks[i] = item with
                {
                    Status = AwayTaskStatus.Failed,
                    UpdatedUtc = UtcNow,
                    ResultSummary = $"Errore durante l'esecuzione: {ex.GetType().Name}."
                };
                changed = true;
            }
        }

        if (changed)
        {
            _store.SaveAwayQueue(state, tasks);
            Audit("away", "process", "Processed", null, $"total={tasks.Count}");
            RaiseStateChanged();
        }

        return BuildReturnSummary(disableAwayMode: false);
    }

    public AwayReturnSummary BuildReturnSummary(bool disableAwayMode = false)
    {
        if (disableAwayMode)
        {
            SetAwayMode(false);
        }

        List<AwayTaskItem> tasks = _store.LoadAwayQueue().Tasks;
        int completed = tasks.Count(t => t.Status == AwayTaskStatus.Completed);
        int pendingConf = tasks.Count(t => t.Status == AwayTaskStatus.PendingConfirmation);
        int blocked = tasks.Count(t => t.Status == AwayTaskStatus.Blocked);
        int failed = tasks.Count(t => t.Status == AwayTaskStatus.Failed);
        int pending = tasks.Count(t => t.Status == AwayTaskStatus.Pending);

        var sb = new StringBuilder();
        sb.AppendLine("**Riepilogo modalità assenza**");
        if (tasks.Count == 0)
        {
            sb.Append("Nessuna attività in coda.");
        }
        else
        {
            sb.AppendLine($"Completate: {completed} · In attesa di conferma: {pendingConf} · Bloccate: {blocked} · Errori: {failed} · Da eseguire: {pending}");
            foreach (AwayTaskItem t in tasks.OrderByDescending(x => x.UpdatedUtc).Take(10))
            {
                string tag = t.Status switch
                {
                    AwayTaskStatus.Completed => "OK",
                    AwayTaskStatus.PendingConfirmation => "CONFERMA",
                    AwayTaskStatus.Blocked => "BLOCCATA",
                    AwayTaskStatus.Failed => "ERRORE",
                    AwayTaskStatus.Cancelled => "ANNULLATA",
                    _ => "IN CODA"
                };
                string detail = string.IsNullOrWhiteSpace(t.ResultSummary) ? (t.BlockReason ?? string.Empty) : t.ResultSummary;
                sb.AppendLine($"- [{tag}] {t.Title}{(string.IsNullOrWhiteSpace(detail) ? string.Empty : " — " + detail)}");
            }
        }

        return new AwayReturnSummary(completed, pendingConf, blocked, failed, pending, sb.ToString().TrimEnd(), tasks);
    }

    // -------------------------------------------------------------------------
    // 4. Conversational Configuration (Preview + Confirm, Never Secrets)
    // -------------------------------------------------------------------------

    public PendingConfigProposal? GetPendingProposal(string conversationId)
    {
        lock (_proposalSync)
        {
            if (!_pendingProposals.TryGetValue(conversationId, out PendingConfigProposal? proposal))
            {
                return null;
            }

            if (UtcNow >= proposal.ExpiresUtc)
            {
                _pendingProposals.Remove(conversationId);
                return null;
            }

            return proposal;
        }
    }

    public async Task<ConversationalConfigResult> TryHandleChatMessageAsync(
        string conversationId,
        string? userMessage,
        CancellationToken cancellationToken = default)
    {
        string raw = (userMessage ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return ConversationalConfigResult.NotMatched;
        }

        string lower = raw.ToLowerInvariant();

        // 1) Check pending proposal confirmation/cancellation first.
        PendingConfigProposal? pending = GetPendingProposal(conversationId);
        if (pending is not null)
        {
            if (IsConfirmPhrase(lower))
            {
                RemovePendingProposal(conversationId);
                return await ApplyProposalAsync(pending, cancellationToken).ConfigureAwait(false);
            }

            if (IsCancelPhrase(lower))
            {
                RemovePendingProposal(conversationId);
                Audit("chat_config", pending.ActionKind.ToString(), "Cancelled", null, "user");
                return new ConversationalConfigResult(true, Applied: false, UserReply: "Modifica annullata. Nessuna impostazione è stata cambiata.");
            }
        }

        // 2) Explicitly block attempts to pass API keys, passwords, or tokens in chat config.
        if (SecretConfigAttemptRegex().IsMatch(raw))
        {
            Audit("chat_config", "secret_attempt", "BlockedSecret", null, "chat");
            return new ConversationalConfigResult(
                true,
                RefusedForSecret: true,
                UserReply: "Per sicurezza non inserire mai chiavi API, password o token in chat. Configurali nella scheda Impostazioni dedicata.");
        }

        // 3) Read-only diagnostics runs immediately (no state mutation).
        if (DiagnosticsCommandRegex().IsMatch(raw))
        {
            DiagnosticsReport report = await RunDiagnosticsAsync(cancellationToken).ConfigureAwait(false);
            return new ConversationalConfigResult(
                true,
                Applied: true,
                UserReply: FormatDiagnosticsForChat(report),
                BadgeLabel: "Grail · Diagnosi");
        }

        // 3b) Implicit scheduled / away-queue requests from chat or voice
        //     (e.g. "Hey Grail, tra un'ora controlla lo stato del PC", "quando non ci sono fai...").
        ConversationalConfigResult? implicitAway = TryHandleImplicitAwaySchedule(raw);
        if (implicitAway is not null)
        {
            return implicitAway;
        }

        // 4) Match state-changing conversational config intents (always preview + confirm!).
        PendingConfigProposal? proposal = TryParseConfigProposal(conversationId, raw);
        if (proposal is null)
        {
            return ConversationalConfigResult.NotMatched;
        }

        if (ContainsSecret(raw))
        {
            Audit("chat_config", proposal.ActionKind.ToString(), "BlockedSecret", null, "chat");
            return new ConversationalConfigResult(
                true,
                RefusedForSecret: true,
                UserReply: "Per sicurezza il messaggio contiene un valore che sembra un segreto o una chiave. Non applico la modifica.");
        }

        lock (_proposalSync)
        {
            _pendingProposals[conversationId] = proposal;
        }

        Audit("chat_config", proposal.ActionKind.ToString(), "PreviewProposed", null, "chat");
        string reply = $"**Anteprima modifica — {proposal.PreviewTitle}**\n{proposal.PreviewDetails}\n\nScrivi **conferma** per applicare oppure **annulla** per lasciare tutto com'è.";
        return new ConversationalConfigResult(true, RequiresConfirmation: true, UserReply: reply);
    }

    private PendingConfigProposal? TryParseConfigProposal(string conversationId, string raw)
    {
        DateTimeOffset now = UtcNow;
        DateTimeOffset expires = now.AddMinutes(AutonomyDefaults.ProposalTtlMinutes);

        if (EnableObserverRegex().IsMatch(raw))
        {
            return new PendingConfigProposal(NewProposalId(), conversationId, ConversationalConfigActionKind.EnableObserver,
                "Attiva Osservatore PC",
                "L'Osservatore PC verrà attivato e controllerà periodicamente salute e sicurezza del PC (solo avvisi, nessuna azione autonoma).",
                null, null, now, expires);
        }

        if (DisableObserverRegex().IsMatch(raw))
        {
            return new PendingConfigProposal(NewProposalId(), conversationId, ConversationalConfigActionKind.DisableObserver,
                "Disattiva Osservatore PC",
                "L'Osservatore PC verrà messo in pausa fino a nuova attivazione.",
                null, null, now, expires);
        }

        if (SilenceTomorrowRegex().IsMatch(raw))
        {
            DateTimeOffset tomorrowMorning = GetTomorrowMorningUtc(now);
            string localStr = tomorrowMorning.ToLocalTime().ToString("dddd HH:mm", CultureInfo.GetCultureInfo("it-IT"));
            return new PendingConfigProposal(NewProposalId(), conversationId, ConversationalConfigActionKind.EnableSilenceUntilTomorrow,
                "Silenzio fino a domani",
                $"Le ore silenziose degli avvisi verranno attivate da subito fino a {localStr} (gli avvisi non urgenti verranno messi in attesa).",
                tomorrowMorning.ToString("O", CultureInfo.InvariantCulture), null, now, expires);
        }

        if (DisableSilenceRegex().IsMatch(raw))
        {
            return new PendingConfigProposal(NewProposalId(), conversationId, ConversationalConfigActionKind.DisableSilence,
                "Disattiva silenzio",
                "Le ore silenziose degli avvisi verranno disattivate.",
                null, null, now, expires);
        }

        if (EnableAwayRegex().IsMatch(raw))
        {
            return new PendingConfigProposal(NewProposalId(), conversationId, ConversationalConfigActionKind.EnableAwayMode,
                "Attiva modalità assenza",
                "Grail lavorerà solo entro i permessi concessi e metterà in attesa le conferme. Invii, pagamenti ed eliminazioni restano sempre bloccati.",
                null, null, now, expires);
        }

        if (DisableAwayRegex().IsMatch(raw))
        {
            return new PendingConfigProposal(NewProposalId(), conversationId, ConversationalConfigActionKind.DisableAwayMode,
                "Disattiva modalità assenza",
                "La modalità assenza verrà spenta e vedrai il riepilogo delle attività.",
                null, null, now, expires);
        }

        Match addFolderMatch = AddFolderRegex().Match(raw);
        if (addFolderMatch.Success)
        {
            string target = addFolderMatch.Groups["folder"].Value.Trim().Trim('.', '!', '?', '"');
            if (!string.IsNullOrWhiteSpace(target))
            {
                string? resolved = ResolveFolderCandidate(target);
                string previewTarget = resolved is not null ? Path.GetFileName(NormalizePath(resolved)) : target;
                return new PendingConfigProposal(NewProposalId(), conversationId, ConversationalConfigActionKind.AddAllowedFolder,
                    "Aggiungi cartella autorizzata",
                    $"La cartella **{previewTarget}** verrà aggiunta alle cartelle autorizzate con livello iniziale **Sola lettura** (il più sicuro).",
                    target, null, now, expires);
            }
        }

        Match leaseMatch = GrantLeaseRegex().Match(raw);
        if (leaseMatch.Success &&
            int.TryParse(leaseMatch.Groups["amount"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int amount))
        {
            string unit = leaseMatch.Groups["unit"].Value.ToLowerInvariant();
            int minutes = unit.StartsWith("or", StringComparison.Ordinal) || unit.StartsWith("h", StringComparison.Ordinal)
                ? amount * 60
                : amount;
            int clamped = Math.Clamp(minutes, AutonomyDefaults.MinLeaseMinutes, AutonomyDefaults.MaxLeaseMinutes);
            string target = leaseMatch.Groups["folder"].Value.Trim().Trim('.', '!', '?', '"');
            // Strip optional trailing "senza chiedere"
            target = TrailingNoAskRegex().Replace(target, string.Empty).Trim();
            if (!string.IsNullOrWhiteSpace(target))
            {
                string expiryLocal = now.AddMinutes(clamped).ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
                return new PendingConfigProposal(NewProposalId(), conversationId, ConversationalConfigActionKind.GrantFolderLease,
                    "Concedi permesso temporaneo",
                    $"Permesso di **scrittura reversibile** sulla cartella **{target}** per **{FormatDuration(clamped)}** (scade alle {expiryLocal}, revocabile in qualsiasi momento). Eliminazioni e azioni irreversibili chiederanno sempre conferma.",
                    target, clamped, now, expires);
            }
        }

        return null;
    }

    private Task<ConversationalConfigResult> ApplyProposalAsync(PendingConfigProposal proposal, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (IsKillSwitchEngaged() && proposal.ActionKind != ConversationalConfigActionKind.RunDiagnostics)
        {
            return Task.FromResult(new ConversationalConfigResult(true, Applied: false,
                UserReply: "Impossibile applicare la modifica: Stop emergenza attivo."));
        }

        switch (proposal.ActionKind)
        {
            case ConversationalConfigActionKind.EnableObserver:
            {
                bool ok = _setObserverEnabled?.Invoke(true) ?? false;
                Audit("chat_config", "EnableObserver", ok ? "Applied" : "NotAvailable", null, "chat");
                return Task.FromResult(new ConversationalConfigResult(true, Applied: ok,
                    UserReply: ok ? "Fatto: Osservatore PC attivato." : "Osservatore PC non è collegato in questo momento."));
            }
            case ConversationalConfigActionKind.DisableObserver:
            {
                bool ok = _setObserverEnabled?.Invoke(false) ?? false;
                Audit("chat_config", "DisableObserver", ok ? "Applied" : "NotAvailable", null, "chat");
                return Task.FromResult(new ConversationalConfigResult(true, Applied: ok,
                    UserReply: ok ? "Fatto: Osservatore PC disattivato." : "Osservatore PC non è collegato in questo momento."));
            }
            case ConversationalConfigActionKind.EnableSilenceUntilTomorrow:
            {
                DateTimeOffset until = DateTimeOffset.TryParse(proposal.TargetValue, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset parsed)
                    ? parsed
                    : GetTomorrowMorningUtc(UtcNow);
                bool ok = _setSilenceUntil?.Invoke(true, until) ?? false;
                Audit("chat_config", "EnableSilenceUntilTomorrow", ok ? "Applied" : "NotAvailable", null, "chat");
                return Task.FromResult(new ConversationalConfigResult(true, Applied: ok,
                    UserReply: ok ? "Fatto: silenzio attivato fino a domani mattina alle 08:00." : "Impossibile aggiornare le ore silenziose in questo momento."));
            }
            case ConversationalConfigActionKind.DisableSilence:
            {
                bool ok = _setSilenceUntil?.Invoke(false, null) ?? false;
                Audit("chat_config", "DisableSilence", ok ? "Applied" : "NotAvailable", null, "chat");
                return Task.FromResult(new ConversationalConfigResult(true, Applied: ok,
                    UserReply: ok ? "Fatto: modalità silenziosa disattivata." : "Impossibile aggiornare le ore silenziose in questo momento."));
            }
            case ConversationalConfigActionKind.AddAllowedFolder:
            {
                string? resolved = ResolveFolderCandidate(proposal.TargetValue);
                string? err = null;
                if (resolved is null || !FileNavigationConfigStore.TryNormalizeFolderCandidate(resolved, out string normalized, out err))
                {
                    return Task.FromResult(new ConversationalConfigResult(true, Applied: false,
                        UserReply: err ?? "Non sono riuscito a trovare o validare quella cartella."));
                }

                if (!Directory.Exists(normalized))
                {
                    return Task.FromResult(new ConversationalConfigResult(true, Applied: false,
                        UserReply: "La cartella indicata non esiste sul disco."));
                }

                bool ok;
                try
                {
                    if (_addAllowedFolder is not null)
                    {
                        ok = _addAllowedFolder(normalized);
                    }
                    else
                    {
                        _fileConfigStore.AddFolder(normalized);
                        ok = true;
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or IOException)
                {
                    return Task.FromResult(new ConversationalConfigResult(true, Applied: false, UserReply: ex.Message));
                }

                // Ensure default most-restrictive level (ReadOnly).
                if (ok)
                {
                    SetFolderAccessLevel(normalized, FolderAccessLevel.ReadOnly, out _);
                }

                Audit("chat_config", "AddAllowedFolder", ok ? "Applied" : "Failed", HashTarget(normalized), "ReadOnly");
                return Task.FromResult(new ConversationalConfigResult(true, Applied: ok,
                    UserReply: ok
                        ? $"Fatto: cartella '{Path.GetFileName(normalized)}' aggiunta in **Sola lettura**."
                        : "Non sono riuscito ad aggiungere la cartella."));
            }
            case ConversationalConfigActionKind.GrantFolderLease:
            {
                LeaseOperationResult res = GrantLease(
                    LeaseScopeKind.FolderReversibleWrite,
                    proposal.TargetValue ?? string.Empty,
                    proposal.DurationMinutes ?? AutonomyDefaults.DefaultLeaseMinutes,
                    reason: "Richiesto in chat con conferma",
                    grantedBy: "chat");
                return Task.FromResult(new ConversationalConfigResult(true, Applied: res.IsSuccess, UserReply: res.Message));
            }
            case ConversationalConfigActionKind.EnableAwayMode:
            {
                SetAwayMode(true);
                return Task.FromResult(new ConversationalConfigResult(true, Applied: true,
                    UserReply: "Fatto: modalità assenza attivata. Invii, pagamenti ed eliminazioni restano bloccati."));
            }
            case ConversationalConfigActionKind.DisableAwayMode:
            {
                AwayReturnSummary summary = BuildReturnSummary(disableAwayMode: true);
                return Task.FromResult(new ConversationalConfigResult(true, Applied: true,
                    UserReply: "Bentornato! Modalità assenza disattivata.\n\n" + summary.PlainTextSummary));
            }
            default:
                return Task.FromResult(ConversationalConfigResult.NotMatched);
        }
    }

    private void RemovePendingProposal(string conversationId)
    {
        lock (_proposalSync)
        {
            _pendingProposals.Remove(conversationId);
        }
    }

    // -------------------------------------------------------------------------
    // 5. Self-Diagnostics & Guided Repair
    // -------------------------------------------------------------------------

    public async Task<DiagnosticsReport> RunDiagnosticsAsync(CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = UtcNow;
        DiagnosticsSnapshotInput input = _diagnosticsProbe is not null
            ? await _diagnosticsProbe(cancellationToken).ConfigureAwait(false)
            : BuildFallbackSnapshot();

        var items = new List<CapabilityCheckItem>(7)
        {
            BuildKeysCheck(input),
            BuildBackendCheck(input),
            BuildDashboardCheck(input),
            BuildMcpCheck(input),
            BuildVoiceCheck(input),
            BuildPermissionsCheck(input),
            BuildDiskSpaceCheck(input)
        };

        int ok = items.Count(i => i.Severity == DiagnosticSeverity.Ok);
        int warn = items.Count(i => i.Severity == DiagnosticSeverity.Warning);
        int err = items.Count(i => i.Severity == DiagnosticSeverity.Error);

        string overall = err > 0
            ? $"Trovati {err} problemi da risolvere e {warn} avvisi. Usa i pulsanti Ripara per sistemarli passo passo."
            : warn > 0
                ? $"Tutto il necessario funziona ({ok}/7 ok), con {warn} controlli da rifinire se ti servono."
                : "Tutte le 7 aree controllate risultano pronte.";

        Audit("diagnostics", "run", err > 0 ? "HasErrors" : warn > 0 ? "HasWarnings" : "AllOk", null, $"ok={ok},warn={warn},err={err}");
        return new DiagnosticsReport(now, ok, warn, err, items, overall);
    }

    private DiagnosticsSnapshotInput BuildFallbackSnapshot()
    {
        IReadOnlyList<FolderRuleView> folders = GetAllFolderRules();
        int activeLeases = GetLeases(includeInactive: false).Count;
        double? freeGb = null;
        double? freePct = null;
        string? driveName = null;

        try
        {
            string? root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            if (!string.IsNullOrWhiteSpace(root))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady && drive.TotalSize > 0)
                {
                    driveName = drive.Name;
                    freeGb = Math.Round(drive.AvailableFreeSpace / (1024d * 1024d * 1024d), 1);
                    freePct = Math.Round(drive.AvailableFreeSpace * 100d / drive.TotalSize, 1);
                }
            }
        }
        catch
        {
            // Ignore disk read errors in restricted environments.
        }

        return new DiagnosticsSnapshotInput(
            HasGeminiKey: false,
            HasGroqKey: false,
            HasOpenRouterKey: false,
            HasCustomKey: false,
            IsCustomLocalOllama: false,
            ActiveProviderLabel: "Non verificato",
            BackendConfigured: false,
            BackendReachable: null,
            BackendStatusNote: "Non configurato",
            DashboardConfigured: false,
            DashboardStatusNote: "Non configurata",
            McpEnabled: false,
            McpApprovedServers: 0,
            McpConnectedServers: 0,
            McpAllowlistCount: 0,
            VoiceSupported: OperatingSystem.IsWindows(),
            VoiceReady: false,
            VoiceStatusNote: "Chiave Gemini non presente",
            AuthorizedFoldersCount: folders.Count,
            MissingAuthorizedFoldersCount: folders.Count(f => !f.ExistsOnDisk),
            WritableFoldersCount: folders.Count(f => f.Level != FolderAccessLevel.ReadOnly),
            ActiveLeasesCount: activeLeases,
            KillSwitchActive: IsKillSwitchEngaged(),
            SystemDriveFreeGb: freeGb,
            SystemDriveFreePercent: freePct,
            SystemDriveName: driveName,
            ObserverEnabled: false,
            PerceptionEnabled: false);
    }

    private static CapabilityCheckItem BuildKeysCheck(DiagnosticsSnapshotInput i)
    {
        var configured = new List<string>();
        if (i.HasGeminiKey) configured.Add("Gemini");
        if (i.HasGroqKey) configured.Add("Groq");
        if (i.HasOpenRouterKey) configured.Add("OpenRouter");
        if (i.HasCustomKey) configured.Add("Personalizzato");
        else if (i.IsCustomLocalOllama) configured.Add("Ollama locale");

        if (configured.Count == 0)
        {
            return new CapabilityCheckItem(
                "keys", "Chiavi AI", DiagnosticSeverity.Error, "Mancanti",
                "Nessuna chiave AI configurata (i valori non vengono mai mostrati). La chat non può rispondere finché non ne inserisci almeno una.",
                "gemini", "Ripara: aggiungi chiave",
                [
                    "Apri Impostazioni → 1. Chiave Gemini e cervello AI.",
                    "Incolla una chiave gratuita Gemini (da Google AI Studio) oppure Groq.",
                    "Premi Salva e poi Testa connessione."
                ]);
        }

        if (!i.HasGeminiKey && !i.IsCustomLocalOllama)
        {
            return new CapabilityCheckItem(
                "keys", "Chiavi AI", DiagnosticSeverity.Warning, "Parziali",
                $"Presenti: {string.Join(", ", configured)}. Manca Gemini (consigliata per voce e contesto pieno).",
                "gemini", "Apri chiavi AI",
                [
                    "Apri Impostazioni → 1. Chiave Gemini e cervello AI.",
                    "Se vuoi usare anche la voce o Gemini principale, aggiungi la chiave Gemini e premi Salva."
                ]);
        }

        return new CapabilityCheckItem(
            "keys", "Chiavi AI", DiagnosticSeverity.Ok, "Pronte",
            $"Presenti: {string.Join(", ", configured)} (attivo: {i.ActiveProviderLabel}). Nessun valore mostrato.",
            null, null, []);
    }

    private static CapabilityCheckItem BuildBackendCheck(DiagnosticsSnapshotInput i)
    {
        if (!i.BackendConfigured)
        {
            return new CapabilityCheckItem(
                "backend", "Backend online", DiagnosticSeverity.Info, "Non impostato",
                "Nessun indirizzo backend configurato. Necessario solo se usi dashboard remota o collegamento con Muse.",
                "agentlink", "Configura backend",
                [
                    "Apri la scheda Dashboard Web o Impostazioni → 4. Ponte AgentLink.",
                    "Inserisci l'indirizzo HTTPS del tuo backend online e salva."
                ]);
        }

        if (i.BackendReachable == false)
        {
            return new CapabilityCheckItem(
                "backend", "Backend online", DiagnosticSeverity.Warning, "Non raggiungibile",
                $"Configurato ma al momento non risponde ({i.BackendStatusNote}). Se è sul piano gratuito potrebbe essere in risveglio.",
                "agentlink", "Ripara backend",
                [
                    "Controlla la connessione internet del PC.",
                    "Attendi 30-60 secondi se il servizio online si stava risvegliando.",
                    "Apri Impostazioni → 4. Ponte AgentLink e verifica indirizzo e chiave."
                ]);
        }

        return new CapabilityCheckItem(
            "backend", "Backend online", DiagnosticSeverity.Ok, "Collegato",
            string.IsNullOrWhiteSpace(i.BackendStatusNote) ? "Backend configurato e raggiungibile." : i.BackendStatusNote,
            null, null, []);
    }

    private static CapabilityCheckItem BuildDashboardCheck(DiagnosticsSnapshotInput i)
    {
        if (!i.DashboardConfigured)
        {
            return new CapabilityCheckItem(
                "dashboard", "Dashboard web", DiagnosticSeverity.Info, "Non impostata",
                "Nessun indirizzo dashboard web salvato. Puoi aggiungerlo se vuoi consultare stato e report dal telefono.",
                "frontend", "Apri Dashboard Web",
                [
                    "Apri la sezione Dashboard Web dalla barra laterale.",
                    "Inserisci l'indirizzo HTTPS della tua dashboard pubblicata e salva."
                ]);
        }

        return new CapabilityCheckItem(
            "dashboard", "Dashboard web", DiagnosticSeverity.Ok, "Pronta",
            string.IsNullOrWhiteSpace(i.DashboardStatusNote) ? "Indirizzo dashboard HTTPS configurato." : i.DashboardStatusNote,
            null, null, []);
    }

    private static CapabilityCheckItem BuildMcpCheck(DiagnosticsSnapshotInput i)
    {
        if (!i.McpEnabled)
        {
            return new CapabilityCheckItem(
                "mcp", "Collegamenti MCP", DiagnosticSeverity.Ok, "Spento",
                "Client MCP disattivato (scelta sicura predefinita). Attivalo solo se vuoi collegare strumenti esterni approvati.",
                null, null, []);
        }

        if (i.McpAllowlistCount == 0 || i.McpApprovedServers == 0)
        {
            return new CapabilityCheckItem(
                "mcp", "Collegamenti MCP", DiagnosticSeverity.Warning, "Nessun server pronto",
                $"Client MCP attivo, ma ci sono {i.McpAllowlistCount} comandi consentiti e {i.McpApprovedServers} server approvati.",
                "skills", "Ripara MCP",
                [
                    "Apri Impostazioni → 11. Skill, MCP e subagenti.",
                    "Aggiungi l'eseguibile consentito (es. npx) alla lista permessi.",
                    "Approva e collega il server desiderato (es. Playwright MCP)."
                ]);
        }

        return new CapabilityCheckItem(
            "mcp", "Collegamenti MCP", DiagnosticSeverity.Ok, "Attivo",
            $"Server approvati: {i.McpApprovedServers} · connessi: {i.McpConnectedServers}.",
            null, null, []);
    }

    private static CapabilityCheckItem BuildVoiceCheck(DiagnosticsSnapshotInput i)
    {
        if (!i.VoiceSupported)
        {
            return new CapabilityCheckItem(
                "voice", "Voce", DiagnosticSeverity.Info, "Non supportata",
                "L'audio nativo richiede Windows.",
                null, null, []);
        }

        if (!i.VoiceReady)
        {
            return new CapabilityCheckItem(
                "voice", "Voce", DiagnosticSeverity.Warning, "Non pronta",
                string.IsNullOrWhiteSpace(i.VoiceStatusNote)
                    ? "La voce richiede una chiave Gemini configurata e il microfono attivo."
                    : i.VoiceStatusNote,
                "gemini", "Ripara voce",
                [
                    "Apri Impostazioni → 1. Chiave Gemini e cervello AI e inserisci una chiave Gemini valida.",
                    "Verifica nelle impostazioni di Windows che il microfono sia consentito per le app desktop."
                ]);
        }

        return new CapabilityCheckItem(
            "voice", "Voce", DiagnosticSeverity.Ok, "Pronta",
            "Chiave Gemini presente e supporto audio Windows disponibile.",
            null, null, []);
    }

    private static CapabilityCheckItem BuildPermissionsCheck(DiagnosticsSnapshotInput i)
    {
        if (i.KillSwitchActive)
        {
            return new CapabilityCheckItem(
                "permissions", "Permessi e cartelle", DiagnosticSeverity.Warning, "Stop emergenza attivo",
                "Lo Stop emergenza è inserito: tutte le azioni e i permessi temporanei sono bloccati.",
                null, null,
                ["Disattiva lo Stop emergenza dalla barra in alto o dall'icona vicino all'orologio quando vuoi riprendere."]);
        }

        if (i.MissingAuthorizedFoldersCount > 0)
        {
            return new CapabilityCheckItem(
                "permissions", "Permessi e cartelle", DiagnosticSeverity.Warning, "Cartelle mancanti",
                $"{i.MissingAuthorizedFoldersCount} cartelle autorizzate non esistono più sul disco (su {i.AuthorizedFoldersCount}).",
                "files", "Ripara cartelle",
                [
                    "Apri Impostazioni → 5. Cartelle autorizzate.",
                    "Rimuovi le cartelle spostate o eliminate e aggiungi i percorsi aggiornati."
                ]);
        }

        if (i.AuthorizedFoldersCount == 0)
        {
            return new CapabilityCheckItem(
                "permissions", "Permessi e cartelle", DiagnosticSeverity.Info, "Nessuna cartella",
                "Nessuna cartella autorizzata (impostazione sicura iniziale). Aggiungine una se vuoi che Grail legga o modifichi file.",
                "files", "Aggiungi cartella",
                [
                    "Apri Impostazioni → 5. Cartelle autorizzate.",
                    "Scegli una cartella (es. Documenti). Partirà sempre in Sola lettura."
                ]);
        }

        return new CapabilityCheckItem(
            "permissions", "Permessi e cartelle", DiagnosticSeverity.Ok, "Pronti",
            $"Cartelle autorizzate: {i.AuthorizedFoldersCount} ({i.WritableFoldersCount} con scrittura) · permessi a tempo attivi: {i.ActiveLeasesCount}.",
            null, null, []);
    }

    private static CapabilityCheckItem BuildDiskSpaceCheck(DiagnosticsSnapshotInput i)
    {
        if (i.SystemDriveFreeGb is null || i.SystemDriveFreePercent is null)
        {
            return new CapabilityCheckItem(
                "disk", "Spazio su disco", DiagnosticSeverity.Info, "Non rilevato",
                "Impossibile leggere lo spazio libero sul disco di sistema in questo momento.",
                null, null, []);
        }

        string drive = string.IsNullOrWhiteSpace(i.SystemDriveName) ? "C:\\" : i.SystemDriveName;
        if (i.SystemDriveFreePercent <= AutonomyDefaults.LowDiskErrorPercent ||
            i.SystemDriveFreeGb <= AutonomyDefaults.LowDiskErrorGb)
        {
            return new CapabilityCheckItem(
                "disk", "Spazio su disco", DiagnosticSeverity.Error, "Quasi pieno",
                $"Sul disco {drive} restano solo {i.SystemDriveFreeGb:0.0} GB liberi ({i.SystemDriveFreePercent:0.0}%).",
                null, null,
                [
                    "In Grail Chat scrivi /clean per vedere un'anteprima sicura dei file temporanei pulibili.",
                    "Oppure svuota il Cestino e libera file grandi non più necessari."
                ]);
        }

        if (i.SystemDriveFreePercent <= AutonomyDefaults.LowDiskWarningPercent ||
            i.SystemDriveFreeGb <= AutonomyDefaults.LowDiskWarningGb)
        {
            return new CapabilityCheckItem(
                "disk", "Spazio su disco", DiagnosticSeverity.Warning, "Spazio basso",
                $"Sul disco {drive} restano {i.SystemDriveFreeGb:0.0} GB liberi ({i.SystemDriveFreePercent:0.0}%).",
                null, null,
                ["Scrivi /disk o /clean in Grail Chat per controllare cosa occupa più spazio (solo anteprima)."]);
        }

        return new CapabilityCheckItem(
            "disk", "Spazio su disco", DiagnosticSeverity.Ok, "Ok",
            $"Sul disco {drive} ci sono {i.SystemDriveFreeGb:0.0} GB liberi ({i.SystemDriveFreePercent:0.0}%).",
            null, null, []);
    }

    private static string FormatDiagnosticsForChat(DiagnosticsReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("**Autodiagnosi Grail**");
        sb.AppendLine(report.OverallSummary);
        sb.AppendLine();
        foreach (CapabilityCheckItem item in report.Items)
        {
            string icon = item.Severity switch
            {
                DiagnosticSeverity.Ok => "OK",
                DiagnosticSeverity.Warning => "ATTENZIONE",
                DiagnosticSeverity.Error => "PROBLEMA",
                _ => "INFO"
            };
            sb.AppendLine($"- **{item.Name}** [{icon} — {item.StatusLabel}]: {item.PlainSummary}");
        }

        sb.AppendLine();
        sb.Append("Per i pulsanti **Ripara** passo passo apri **Impostazioni → 13. Autonomia sicura**.");
        return sb.ToString();
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private bool IsKillSwitchEngaged() =>
        _killSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() ?? false);

    private bool ContainsSecret(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        IEnumerable<string?>? extra = null;
        try
        {
            extra = _extraSecretsProvider?.Invoke();
        }
        catch
        {
            // Ignore secret provider failures; built-in patterns still run.
        }

        return MemorySecretGuard.ContainsSecret(text, extra);
    }

    private static bool IsAwayForbiddenRequest(string title, string instruction, string? toolName, out string? reason)
    {
        reason = null;
        if (!string.IsNullOrWhiteSpace(toolName) &&
            (AutonomyDefaults.ForbiddenAutonomousTools.Contains(toolName) ||
             toolName.StartsWith("elevated_", StringComparison.OrdinalIgnoreCase)))
        {
            reason = "In modalità assenza sono vietati invii, pagamenti, eliminazioni e modifiche di sistema.";
            return true;
        }

        string combined = $"{title} {instruction}".ToLowerInvariant();
        foreach (string kw in AutonomyDefaults.AwayForbiddenKeywords)
        {
            if (Regex.IsMatch(combined, $@"\b{Regex.Escape(kw)}\b", RegexOptions.CultureInvariant))
            {
                reason = $"In modalità assenza sono vietati invii, pagamenti ed eliminazioni (rilevato: '{kw}').";
                return true;
            }
        }

        return false;
    }

    private string? ResolveFolderCandidate(string? raw)
    {
        string trimmed = (raw ?? string.Empty).Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return null;
        }

        if (Path.IsPathFullyQualified(trimmed))
        {
            return trimmed;
        }

        string? alias = _specialFolderResolver(trimmed);
        if (!string.IsNullOrWhiteSpace(alias))
        {
            return alias;
        }

        // Also match leaf name of an already-authorized folder.
        IReadOnlyList<string> allowed = _fileConfigStore.Load().AllowedFolders;
        List<string> matches = allowed
            .Where(a => string.Equals(Path.GetFileName(NormalizePath(a)), trimmed, _pathComparison))
            .ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private static string? ResolveDefaultAlias(string alias)
    {
        return alias.Trim().ToLowerInvariant() switch
        {
            "documenti" or "documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "immagini" or "pictures" => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "musica" or "music" => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            "video" or "videos" => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            "download" or "downloads" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            _ => null
        };
    }

    private bool IsSameOrChildPath(string candidate, string root)
    {
        if (string.Equals(candidate, root, _pathComparison))
        {
            return true;
        }

        string rootWithSep = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return candidate.StartsWith(rootWithSep, _pathComparison);
    }

    private static string NormalizePath(string path)
    {
        string full = Path.GetFullPath(path);
        string root = Path.GetPathRoot(full) ?? string.Empty;
        return full.Length > root.Length
            ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : full;
    }

    private static string HashTarget(string target)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(target.ToLowerInvariant()));
        return Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }

    private static void TrimInactiveLeases(List<AuthorizationLease> leases, DateTimeOffset now)
    {
        // Keep all active leases plus at most 30 recent inactive entries.
        var inactive = leases.Where(l => !l.IsActiveAt(now)).OrderByDescending(l => l.CreatedUtc).Skip(30).Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        if (inactive.Count > 0)
        {
            leases.RemoveAll(l => inactive.Contains(l.Id));
        }
    }

    private static DateTimeOffset GetTomorrowMorningUtc(DateTimeOffset nowUtc)
    {
        DateTime localTomorrow = nowUtc.ToLocalTime().Date.AddDays(1).AddHours(8);
        return new DateTimeOffset(localTomorrow, TimeZoneInfo.Local.GetUtcOffset(localTomorrow)).ToUniversalTime();
    }

    private static string NewProposalId() => "prop_" + Guid.NewGuid().ToString("N")[..8];

    private static bool IsConfirmPhrase(string lower) =>
        lower is "conferma" or "confermo" or "sì" or "si" or "ok" or "procedi" or "applica" or "vai" or "yes" or "confirm";

    private static bool IsCancelPhrase(string lower) =>
        lower is "annulla" or "no" or "ferma" or "cancella" or "stop" or "cancel";

    public static string FormatFolderLevel(FolderAccessLevel level) => level switch
    {
        FolderAccessLevel.ReadOnly => "Sola lettura",
        FolderAccessLevel.WriteWithConfirmation => "Scrittura con conferma",
        FolderAccessLevel.ReversibleWriteFree => "Scrittura libera reversibile",
        _ => "Sola lettura"
    };

    public static string FormatDuration(int minutes)
    {
        if (minutes < 60)
        {
            return minutes == 1 ? "1 minuto" : $"{minutes} minuti";
        }

        int hours = minutes / 60;
        int rem = minutes % 60;
        string hText = hours == 1 ? "1 ora" : $"{hours} ore";
        return rem == 0 ? hText : $"{hText} e {rem} min";
    }

    private void Audit(string category, string operation, string outcome, string? targetHash, string summary)
    {
        try
        {
            _auditSink?.RecordAutonomyAudit(category, operation, outcome, targetHash, summary);
        }
        catch
        {
            // Audit failure must never crash the caller.
        }
    }

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    [GeneratedRegex(@"\b(imposta|salva|inserisci|cambia|aggiorna|aggiungi)\s+(la\s+)?(chiave|api\s*key|password|token|passphrase|segreto)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretConfigAttemptRegex();

    [GeneratedRegex(@"^(esegui\s+|fai\s+|avvia\s+)?(una\s+|un[a']?\s+)?(autodiagnosi|diagnosi(\s+grail)?|controlla\s+(lo\s+)?stato(\s+di)?\s+grail|stato\s+capacit[àa]|self[- ]?check)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DiagnosticsCommandRegex();

    [GeneratedRegex(@"^(attiva|accendi)\s+(l['’]?\s*)?(osservatore(\s+pc)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EnableObserverRegex();

    [GeneratedRegex(@"^(disattiva|spegni|ferma)\s+(l['’]?\s*)?(osservatore(\s+pc)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DisableObserverRegex();

    [GeneratedRegex(@"^(attiva\s+)?(il\s+|la\s+)?(modalit[àa]\s+)?(silenzio|silenziosa|non\s+disturbare)\s+fino\s+a\s+domani(\s+mattina)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SilenceTomorrowRegex();

    [GeneratedRegex(@"^(togli|disattiva|spegni)\s+(il\s+|la\s+)?(modalit[àa]\s+)?(silenzio|silenziosa|non\s+disturbare)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DisableSilenceRegex();

    [GeneratedRegex(@"^((attiva|accendi)\s+(la\s+)?modalit[àa]\s+assenza|modalit[àa]\s+assenza\s+on|sono\s+via)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EnableAwayRegex();

    [GeneratedRegex(@"^((disattiva|spegni|esci\s+dalla)\s+(la\s+)?modalit[àa]\s+assenza|modalit[àa]\s+assenza\s+off|sono\s+tornato)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DisableAwayRegex();

    [GeneratedRegex(@"^(aggiungi|autorizza)\s+(la\s+)?cartella\s+(?<folder>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AddFolderRegex();

    [GeneratedRegex(@"^(?:per\s+(?<amount>\d+)\s*(?<unit>minuti|minuto|min|ore|ora|h)\s+(?:puoi\s+)?(?:modificare|scrivere\s+(?:in|su))\s+(?<folder>.+)|(?:concedi\s+)?permesso\s+(?:di\s+)?(?<amount>\d+)\s*(?<unit>minuti|minuto|min|ore|ora|h)\s+(?:su|in)\s+(?<folder>.+))$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GrantLeaseRegex();

    private ConversationalConfigResult? TryHandleImplicitAwaySchedule(string raw)
    {
        if (IsKillSwitchEngaged())
        {
            return null;
        }

        string cleaned = LeadingWakePrefixRegex().Replace(raw, string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return null;
        }

        string? actionText = null;
        DateTimeOffset? scheduledFor = null;
        string? whenLabel = null;
        DateTimeOffset now = UtcNow;

        Match halfHour = ImplicitAwayHalfHourRegex().Match(cleaned);
        Match oneHour = ImplicitAwayOneHourRegex().Match(cleaned);
        Match rel = ImplicitAwayRelativeRegex().Match(cleaned);
        Match whenAway = ImplicitAwayPhraseRegex().Match(cleaned);

        if (halfHour.Success)
        {
            actionText = halfHour.Groups["action"].Value.Trim().TrimEnd('.', '!', '?');
            scheduledFor = now.AddMinutes(30);
            whenLabel = "tra 30 minuti";
        }
        else if (oneHour.Success)
        {
            actionText = oneHour.Groups["action"].Value.Trim().TrimEnd('.', '!', '?');
            scheduledFor = now.AddHours(1);
            whenLabel = "tra 1 ora";
        }
        else if (rel.Success && int.TryParse(rel.Groups["amount"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int amt) && amt > 0)
        {
            string unit = rel.Groups["unit"].Value.ToLowerInvariant();
            int minutes = unit.StartsWith("or", StringComparison.Ordinal) || unit.StartsWith("h", StringComparison.Ordinal)
                ? Math.Min(amt * 60, 24 * 60)
                : Math.Min(amt, 24 * 60);
            actionText = rel.Groups["action"].Value.Trim().TrimEnd('.', '!', '?');
            scheduledFor = now.AddMinutes(minutes);
            whenLabel = $"tra {FormatDuration(minutes)}";
        }
        else if (whenAway.Success)
        {
            actionText = whenAway.Groups["action"].Value.Trim().TrimEnd('.', '!', '?');
            whenLabel = "in tua assenza";
        }

        if (string.IsNullOrWhiteSpace(actionText) || actionText.Length < 4)
        {
            return null;
        }

        // Ignore reminder phrases handled separately by PerceptionService.
        if (actionText.StartsWith("ricordami", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        AwayTaskOperationResult result = EnqueueAwayTask(
            title: actionText.Length <= 80 ? actionText : actionText[..80] + "…",
            instruction: actionText,
            scheduledForUtc: scheduledFor);

        if (!result.IsSuccess)
        {
            return new ConversationalConfigResult(true, Applied: false, RefusedForSecret: ContainsSecret(actionText), UserReply: result.Message, BadgeLabel: "Grail · Coda");
        }

        if (result.Task?.Status == AwayTaskStatus.Blocked)
        {
            return new ConversationalConfigResult(
                true,
                Applied: false,
                UserReply: $"Per sicurezza non posso eseguire «{actionText}» in automatico ({result.Task.BlockReason}). Invii, pagamenti ed eliminazioni richiedono sempre la tua conferma diretta.",
                BadgeLabel: "Grail · Coda");
        }

        string timeHint = scheduledFor.HasValue
            ? $" ({whenLabel}, alle {scheduledFor.Value.ToLocalTime():HH:mm})"
            : $" ({whenLabel})";
        return new ConversationalConfigResult(
            true,
            Applied: true,
            UserReply: $"Fatto: ho messo in coda **«{actionText}»**{timeHint}. Se richiede azioni rischiose ti chiederò conferma; puoi vederla o annullarla in **Impostazioni → Autonomia sicura**.",
            BadgeLabel: "Grail · Coda");
    }

    [GeneratedRegex(@"^(?:hey\s+grail|ehi\s+grail|ciao\s+grail|grail)[\s,:\-]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeadingWakePrefixRegex();

    [GeneratedRegex(@"^(?:tra|fra)\s+mezz['’]?ora[\s,]+(?<action>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ImplicitAwayHalfHourRegex();

    [GeneratedRegex(@"^(?:tra|fra)\s+un['’]?ora[\s,]+(?<action>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ImplicitAwayOneHourRegex();

    [GeneratedRegex(@"^(?:tra|fra)\s+(?<amount>\d{1,3})\s*(?<unit>minuti|minuto|min|ore|ora|h)[\s,]+(?<action>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ImplicitAwayRelativeRegex();

    [GeneratedRegex(@"^(?:quando\s+non\s+ci\s+sono|mentre\s+sono\s+via|in\s+mia\s+assenza|appena\s+esco|pi[ùu]\s+tardi\s+quando\s+esco)[\s,]+(?<action>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ImplicitAwayPhraseRegex();

    [GeneratedRegex(@"\s+senza\s+chiedere(\s+conferma)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingNoAskRegex();
}
