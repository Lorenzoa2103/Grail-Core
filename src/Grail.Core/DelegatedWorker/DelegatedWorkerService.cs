using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Tools;

namespace Grail.Core.DelegatedWorker;

/// <summary>
/// Orchestrates Grail's Delegated Worker with two interchangeable real engines:
/// 1) Local self-hosted n8n (default, loopback-only, protected by DPAPI shared secret + HMAC-SHA256).
/// 2) Optional Zapier cloud Catch Hooks (HTTPS-only on hooks.zapier.com, honest free-tier & third-party notice).
/// Enforces identical Grail PolicyEngine, KillSwitch, outbound secret leak guard, untrusted-output framing,
/// and metadata-only audit logging across both engines.
/// </summary>
public sealed class DelegatedWorkerService : IAsyncDisposable
{
    private readonly DelegatedWorkerConfigStore _configStore;
    private readonly DelegatedWorkerSecretStore _secretStore;
    private readonly IN8nRuntimeManager _n8nRuntime;
    private readonly HttpClient _httpClient;
    private readonly PolicyEngine _policyEngine;
    private readonly KillSwitch _killSwitch;
    private readonly SharedKillSwitchState? _sharedKillSwitch;
    private readonly IDelegatedWorkerAuditSink? _auditSink;
    private readonly Func<IEnumerable<string?>>? _extraSecretsProvider;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _gate = new();

    private DelegatedWorkerSettings _settings;
    private DelegatedWorkerStatusSnapshot? _lastSnapshot;

    public event EventHandler<DelegatedWorkerStatusSnapshot>? StatusChanged;

    public DelegatedWorkerService(
        DelegatedWorkerConfigStore configStore,
        DelegatedWorkerSecretStore secretStore,
        IN8nRuntimeManager n8nRuntime,
        HttpClient httpClient,
        PolicyEngine policyEngine,
        KillSwitch killSwitch,
        SharedKillSwitchState? sharedKillSwitch = null,
        IDelegatedWorkerAuditSink? auditSink = null,
        Func<IEnumerable<string?>>? extraSecretsProvider = null,
        TimeProvider? timeProvider = null)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _secretStore = secretStore ?? throw new ArgumentNullException(nameof(secretStore));
        _n8nRuntime = n8nRuntime ?? throw new ArgumentNullException(nameof(n8nRuntime));
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _policyEngine = policyEngine ?? throw new ArgumentNullException(nameof(policyEngine));
        _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
        _sharedKillSwitch = sharedKillSwitch;
        _auditSink = auditSink;
        _extraSecretsProvider = extraSecretsProvider;
        _timeProvider = timeProvider ?? TimeProvider.System;

        _settings = _configStore.Load();
    }

    public DelegatedWorkerSettings Settings
    {
        get
        {
            lock (_gate)
            {
                return _settings;
            }
        }
    }

    public IReadOnlyList<DelegatedWorkflowDefinition> GetWorkflows() =>
        Settings.Workflows ?? [];

    public IReadOnlyList<string> CollectLocalSecrets() =>
        _secretStore.CollectAllSecrets();

    public string GetOrCreateN8nWebhookSecret()
    {
        string secret = _secretStore.GetOrCreateN8nWebhookSecret();
        Audit("config_change", DelegatedWorkerEngine.N8nLocal, null, DelegatedWorkerOutcome.Succeeded, null, 0, 0, 0, ToolRiskLevel.ReversibleWrite, "WebhookSecretReady", "Segreto webhook locale n8n pronto.");
        return secret;
    }

    public string RotateN8nWebhookSecret()
    {
        string secret = _secretStore.RotateN8nWebhookSecret();
        Audit("config_change", DelegatedWorkerEngine.N8nLocal, null, DelegatedWorkerOutcome.Succeeded, null, 0, 0, 0, ToolRiskLevel.ReversibleWrite, "WebhookSecretRotated", "Segreto webhook locale n8n rigenerato.");
        return secret;
    }

    public async Task<DelegatedWorkerSettings> SetEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        DelegatedWorkerSettings updated = UpdateSettings(s => s with { Enabled = enabled });
        if (enabled && updated.ActiveEngine == DelegatedWorkerEngine.N8nLocal)
        {
            // Ensure local webhook secret exists as soon as the worker is enabled.
            _ = _secretStore.GetOrCreateN8nWebhookSecret();
        }
        else if (!enabled && _n8nRuntime.IsManagedProcessRunning)
        {
            await _n8nRuntime.StopAsync(cancellationToken).ConfigureAwait(false);
        }

        Audit("config_change", updated.ActiveEngine, null, DelegatedWorkerOutcome.Succeeded, null, 0, 0, 0, ToolRiskLevel.ReversibleWrite, enabled ? "WorkerEnabled" : "WorkerDisabled", enabled ? "Operaio delegato attivato." : "Operaio delegato disattivato.");
        await RefreshStatusAsync(probeN8nHealth: false, cancellationToken).ConfigureAwait(false);
        return updated;
    }

    public async Task<DelegatedWorkerSettings> SetActiveEngineAsync(DelegatedWorkerEngine engine, CancellationToken cancellationToken = default)
    {
        DelegatedWorkerSettings updated = UpdateSettings(s => s with { ActiveEngine = engine });
        if (engine == DelegatedWorkerEngine.N8nLocal && updated.Enabled)
        {
            _ = _secretStore.GetOrCreateN8nWebhookSecret();
        }
        else if (engine != DelegatedWorkerEngine.N8nLocal && _n8nRuntime.IsManagedProcessRunning)
        {
            // One active engine at a time: stop local n8n immediately so it uses 0 RAM/CPU when Zapier is chosen.
            await _n8nRuntime.StopAsync(cancellationToken).ConfigureAwait(false);
        }

        Audit("config_change", engine, null, DelegatedWorkerOutcome.Succeeded, null, 0, 0, 0, ToolRiskLevel.ReversibleWrite, "EngineChanged", $"Motore attivo impostato su {engine}.");
        await RefreshStatusAsync(probeN8nHealth: engine == DelegatedWorkerEngine.N8nLocal, cancellationToken).ConfigureAwait(false);
        return updated;
    }

    public DelegatedWorkerSettings SetAutoStartN8n(bool autoStart)
    {
        DelegatedWorkerSettings updated = UpdateSettings(s => s with { AutoStartN8n = autoStart });
        Audit("config_change", updated.ActiveEngine, null, DelegatedWorkerOutcome.Succeeded, null, 0, 0, 0, ToolRiskLevel.ReversibleWrite, "AutoStartChanged", autoStart ? "Avvio automatico n8n attivato." : "Avvio automatico n8n disattivato.");
        return updated;
    }

    public bool TrySetN8nPort(int port, out string message)
    {
        if (port is < DelegatedWorkerDefaults.MinPort or > DelegatedWorkerDefaults.MaxPort)
        {
            message = $"Inserisci una porta compresa tra {DelegatedWorkerDefaults.MinPort} e {DelegatedWorkerDefaults.MaxPort}.";
            return false;
        }

        DelegatedWorkerSettings updated = UpdateSettings(s => s with { N8nPort = port });
        Audit("config_change", updated.ActiveEngine, null, DelegatedWorkerOutcome.Succeeded, null, 0, 0, 0, ToolRiskLevel.ReversibleWrite, "N8nPortChanged", $"Porta locale n8n impostata su {port}.");
        message = $"Porta locale n8n salvata: 127.0.0.1:{port}.";
        return true;
    }

    public bool TryAddOrUpdateWorkflow(
        string name,
        string description,
        DelegatedWorkerEngine engine,
        string? n8nWebhookPath,
        string? zapierWebhookUrl,
        ToolRiskLevel riskLevel,
        out DelegatedWorkflowDefinition? saved,
        out string message,
        string? explicitId = null,
        bool isExample = false)
    {
        saved = null;
        string cleanName = (name ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanName) || cleanName.Length > 80)
        {
            message = "Inserisci un nome per il flusso (massimo 80 caratteri).";
            return false;
        }

        string id = string.IsNullOrWhiteSpace(explicitId)
            ? DelegatedWorkerGuards.SlugifyWorkflowId(cleanName)
            : explicitId.Trim();

        string? cleanN8nPath = null;
        bool hasZapierUrl = false;
        string? validatedZapierUrl = null;

        if (engine == DelegatedWorkerEngine.N8nLocal)
        {
            if (!DelegatedWorkerGuards.TryValidateN8nWebhookPath(n8nWebhookPath, out cleanN8nPath, out string? pathErr))
            {
                message = pathErr ?? "Percorso webhook n8n non valido.";
                return false;
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(zapierWebhookUrl))
            {
                if (!DelegatedWorkerGuards.TryValidateZapierWebhookUrl(zapierWebhookUrl, out Uri? parsedZapier, out string? urlErr))
                {
                    message = urlErr ?? "URL Zapier non valido.";
                    return false;
                }

                validatedZapierUrl = parsedZapier!.AbsoluteUri;
                hasZapierUrl = true;
            }
            else if (!isExample)
            {
                message = "Inserisci l'URL Catch Hook Zapier (https://hooks.zapier.com/hooks/catch/...).";
                return false;
            }
        }

        var wf = new DelegatedWorkflowDefinition(
            Id: id,
            Name: cleanName,
            Description: (description ?? string.Empty).Trim(),
            Engine: engine,
            N8nWebhookPath: cleanN8nPath,
            HasZapierWebhookUrl: hasZapierUrl,
            RiskLevel: riskLevel == ToolRiskLevel.DestructiveOrAdmin ? ToolRiskLevel.DestructiveOrAdmin : ToolRiskLevel.ReversibleWrite,
            IsExample: isExample);

        DelegatedWorkerSettings current = Settings;
        var list = new List<DelegatedWorkflowDefinition>(current.Workflows ?? []);
        int existingIdx = list.FindIndex(w => string.Equals(w.Id, id, StringComparison.OrdinalIgnoreCase));
        if (existingIdx >= 0)
        {
            list[existingIdx] = wf;
        }
        else
        {
            if (list.Count >= DelegatedWorkerDefaults.MaxWorkflows)
            {
                message = $"Raggiunto il limite massimo di {DelegatedWorkerDefaults.MaxWorkflows} flussi configurati.";
                return false;
            }

            list.Add(wf);
        }

        if (validatedZapierUrl is not null)
        {
            _secretStore.SetZapierWebhookUrl(id, validatedZapierUrl);
        }
        else if (engine == DelegatedWorkerEngine.N8nLocal)
        {
            _secretStore.RemoveZapierWebhookUrl(id);
        }

        UpdateSettings(s => s with { Workflows = list });
        saved = wf;

        Audit("config_change", engine, DelegatedWorkerGuards.HashIdentifier(id), DelegatedWorkerOutcome.Succeeded, null, 0, 0, 0, wf.EffectiveRiskLevel, "WorkflowSaved", $"Flusso salvato su {engine}.");
        message = $"Flusso \"{cleanName}\" salvato nell'elenco autorizzato ({FormatEngineLabel(engine)}).";
        return true;
    }

    public bool RemoveWorkflow(string workflowId)
    {
        if (string.IsNullOrWhiteSpace(workflowId))
        {
            return false;
        }

        string id = workflowId.Trim();
        DelegatedWorkerSettings current = Settings;
        var list = new List<DelegatedWorkflowDefinition>(current.Workflows ?? []);
        int idx = list.FindIndex(w => string.Equals(w.Id, id, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
        {
            return false;
        }

        DelegatedWorkflowDefinition removed = list[idx];
        list.RemoveAt(idx);
        _secretStore.RemoveZapierWebhookUrl(id);
        UpdateSettings(s => s with { Workflows = list });

        Audit("config_change", removed.Engine, DelegatedWorkerGuards.HashIdentifier(id), DelegatedWorkerOutcome.Succeeded, null, 0, 0, 0, removed.EffectiveRiskLevel, "WorkflowRemoved", "Flusso rimosso.");
        return true;
    }

    public DelegatedWorkerStatusSnapshot GetCachedStatus()
    {
        lock (_gate)
        {
            if (_lastSnapshot is not null)
            {
                return _lastSnapshot;
            }
        }

        return BuildStatusSnapshot(Settings, _n8nRuntime.InspectEnvironment(Settings.N8nPort));
    }

    public async Task<DelegatedWorkerStatusSnapshot> RefreshStatusAsync(bool probeN8nHealth = true, CancellationToken cancellationToken = default)
    {
        DelegatedWorkerSettings current = Settings;
        N8nEnvironmentStatus env = _n8nRuntime.InspectEnvironment(current.N8nPort);

        if (probeN8nHealth && DelegatedWorkerGuards.TryBuildN8nHealthUri(current.N8nPort, out Uri? healthUri))
        {
            bool healthy = await ProbeHealthEndpointAsync(healthUri!, cancellationToken).ConfigureAwait(false);
            string updatedSummary = healthy
                ? $"n8n locale attivo e raggiungibile su {env.BaseUrl}."
                : env.N8nInstalled
                    ? $"n8n locale installato ({env.N8nVersion ?? "presente"}) ma al momento spento o non raggiungibile su {env.BaseUrl}."
                    : env.HonestSummary;

            env = env with { IsHealthy = healthy, HonestSummary = updatedSummary };
        }

        DelegatedWorkerStatusSnapshot snapshot = BuildStatusSnapshot(current, env);
        PublishSnapshot(snapshot);
        return snapshot;
    }

    public async Task<N8nInstallResult> InstallN8nAsync(CancellationToken cancellationToken = default)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("install", DelegatedWorkerEngine.N8nLocal, null, DelegatedWorkerOutcome.BlockedKillSwitch, null, 0, 0, 0, ToolRiskLevel.ReversibleWrite, "KillSwitchActive", "Installazione bloccata da Stop emergenza.");
            return new N8nInstallResult(false, "blocked", null, null, "Operazione bloccata dallo Stop emergenza globale.");
        }

        var sw = Stopwatch.StartNew();
        N8nInstallResult result = await _n8nRuntime.InstallN8nAsync(cancellationToken).ConfigureAwait(false);
        sw.Stop();

        if (result.IsSuccess)
        {
            _ = _secretStore.GetOrCreateN8nWebhookSecret();
            _ = _secretStore.GetOrCreateN8nEncryptionKey();
        }

        Audit("install", DelegatedWorkerEngine.N8nLocal, null,
            result.IsSuccess ? DelegatedWorkerOutcome.Succeeded : DelegatedWorkerOutcome.Failed,
            null, (int)sw.ElapsedMilliseconds, 0, 0, ToolRiskLevel.ReversibleWrite,
            result.IsSuccess ? "N8nInstalled" : "N8nInstallFailed",
            $"method={result.Method}");

        await RefreshStatusAsync(probeN8nHealth: false, cancellationToken).ConfigureAwait(false);
        return result;
    }

    public async Task<N8nInstallResult> InstallNodeGuidedAsync(CancellationToken cancellationToken = default)
    {
        if (IsKillSwitchEngaged())
        {
            return new N8nInstallResult(false, "blocked", null, null, "Operazione bloccata dallo Stop emergenza globale.");
        }

        N8nInstallResult result = await _n8nRuntime.InstallNodeGuidedAsync(cancellationToken).ConfigureAwait(false);
        await RefreshStatusAsync(probeN8nHealth: false, cancellationToken).ConfigureAwait(false);
        return result;
    }

    public async Task<N8nProcessResult> StartN8nAsync(CancellationToken cancellationToken = default)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("start", DelegatedWorkerEngine.N8nLocal, null, DelegatedWorkerOutcome.BlockedKillSwitch, null, 0, 0, 0, ToolRiskLevel.ReversibleWrite, "KillSwitchActive", "Avvio n8n bloccato da Stop emergenza.");
            return new N8nProcessResult(false, false, "Operazione bloccata dallo Stop emergenza globale.");
        }

        DelegatedWorkerSettings current = Settings;
        _ = _secretStore.GetOrCreateN8nWebhookSecret();
        string encryptionKey = _secretStore.GetOrCreateN8nEncryptionKey();

        var sw = Stopwatch.StartNew();
        N8nProcessResult result = await _n8nRuntime.StartAsync(current.N8nPort, encryptionKey, cancellationToken).ConfigureAwait(false);
        sw.Stop();

        Audit("start", DelegatedWorkerEngine.N8nLocal, null,
            result.IsSuccess ? DelegatedWorkerOutcome.Succeeded : DelegatedWorkerOutcome.Failed,
            null, (int)sw.ElapsedMilliseconds, 0, 0, ToolRiskLevel.ReversibleWrite,
            result.IsSuccess ? "N8nStarted" : "N8nStartFailed",
            $"port={current.N8nPort}");

        await RefreshStatusAsync(probeN8nHealth: result.IsSuccess, cancellationToken).ConfigureAwait(false);
        return result;
    }

    public async Task<N8nProcessResult> StopN8nAsync(CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        N8nProcessResult result = await _n8nRuntime.StopAsync(cancellationToken).ConfigureAwait(false);
        sw.Stop();

        Audit("stop", DelegatedWorkerEngine.N8nLocal, null,
            result.IsSuccess ? DelegatedWorkerOutcome.Succeeded : DelegatedWorkerOutcome.Failed,
            null, (int)sw.ElapsedMilliseconds, 0, 0, ToolRiskLevel.ReversibleWrite,
            result.IsSuccess ? "N8nStopped" : "N8nStopFailed",
            "n8n locale fermato.");

        await RefreshStatusAsync(probeN8nHealth: false, cancellationToken).ConfigureAwait(false);
        return result;
    }

    public async Task AutoStartIfConfiguredAsync(CancellationToken cancellationToken = default)
    {
        DelegatedWorkerSettings current = Settings;
        if (!current.Enabled || !current.AutoStartN8n || current.ActiveEngine != DelegatedWorkerEngine.N8nLocal || IsKillSwitchEngaged())
        {
            return;
        }

        N8nEnvironmentStatus env = _n8nRuntime.InspectEnvironment(current.N8nPort);
        if (env.N8nInstalled && !env.IsManagedProcessRunning)
        {
            await StartN8nAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public bool TryOpenN8nEditor(out string message) =>
        _n8nRuntime.TryOpenEditorInBrowser(Settings.N8nPort, out message);

    public bool TryOpenZapier(out string message) =>
        _n8nRuntime.TryOpenExternalUrl(DelegatedWorkerDefaults.OfficialZapierZapsUrl, out message);

    public bool TryOpenN8nDocs(out string message) =>
        _n8nRuntime.TryOpenExternalUrl(DelegatedWorkerDefaults.OfficialN8nDocsUrl, out message);

    /// <summary>
    /// Executes an allowlisted workflow through its configured engine (n8n local or Zapier cloud).
    /// PolicyEngine, KillSwitch, outbound secret leak guard, untrusted-output framing, and metadata-only audit
    /// apply identically to both engines.
    /// </summary>
    public async Task<DelegatedWorkflowRunResult> RunWorkflowAsync(
        string workflowIdOrName,
        JsonElement? payloadData = null,
        string? note = null,
        bool alreadyConfirmedStandardByPolicy = false,
        bool isAwayExecution = false,
        CancellationToken cancellationToken = default)
    {
        DelegatedWorkerSettings current = Settings;
        string rawQuery = (workflowIdOrName ?? string.Empty).Trim();

        if (IsKillSwitchEngaged())
        {
            Audit("run_workflow", current.ActiveEngine, null, DelegatedWorkerOutcome.BlockedKillSwitch, null, 0, 0, 0, ToolRiskLevel.ReversibleWrite, "KillSwitchActive", "Bloccato da Stop emergenza.");
            return new DelegatedWorkflowRunResult(false, DelegatedWorkerOutcome.BlockedKillSwitch, current.ActiveEngine, rawQuery, rawQuery, null, 0,
                "Esecuzione bloccata dallo Stop emergenza globale.");
        }

        if (!current.Enabled)
        {
            Audit("run_workflow", current.ActiveEngine, null, DelegatedWorkerOutcome.Disabled, null, 0, 0, 0, ToolRiskLevel.ReversibleWrite, "WorkerDisabled", "Operaio delegato spento.");
            return new DelegatedWorkflowRunResult(false, DelegatedWorkerOutcome.Disabled, current.ActiveEngine, rawQuery, rawQuery, null, 0,
                "L'operaio delegato è disattivato. Attivalo in Impostazioni → 17. Operaio delegato.");
        }

        if (string.IsNullOrWhiteSpace(rawQuery))
        {
            return new DelegatedWorkflowRunResult(false, DelegatedWorkerOutcome.InvalidArguments, current.ActiveEngine, string.Empty, string.Empty, null, 0,
                "Specifica l'ID o il nome del flusso da avviare.");
        }

        DelegatedWorkflowDefinition? workflow = FindWorkflow(current.Workflows ?? [], rawQuery);
        if (workflow is null)
        {
            Audit("run_workflow", current.ActiveEngine, DelegatedWorkerGuards.HashIdentifier(rawQuery), DelegatedWorkerOutcome.WorkflowNotFound, null, 0, 0, 0, ToolRiskLevel.ReversibleWrite, "WorkflowNotFound", "Flusso non in allowlist.");
            return new DelegatedWorkflowRunResult(false, DelegatedWorkerOutcome.WorkflowNotFound, current.ActiveEngine, rawQuery, rawQuery, null, 0,
                $"Flusso \"{rawQuery}\" non trovato tra quelli configurati. Aggiungilo prima in Impostazioni → 17. Operaio delegato.");
        }

        string wfHash = DelegatedWorkerGuards.HashIdentifier(workflow.Id);
        ToolRiskLevel risk = workflow.EffectiveRiskLevel;

        // Enforce Grail PolicyEngine identically on both n8n and Zapier.
        // Sensitive workflows (DestructiveOrAdmin) ALWAYS require direct local PolicyEngine confirmation.
        bool needsPolicyEval = !alreadyConfirmedStandardByPolicy || risk == ToolRiskLevel.DestructiveOrAdmin;
        if (needsPolicyEval)
        {
            string engineLabel = workflow.Engine == DelegatedWorkerEngine.ZapierCloud
                ? "Zapier cloud (dati su server terzi)"
                : "n8n locale (127.0.0.1)";
            var descriptor = new PolicyDescriptorTool(
                $"worker_run_workflow:{workflow.Id}",
                $"Avvia flusso '{workflow.Name}' su {engineLabel}",
                risk);

            using JsonDocument previewDoc = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                workflow = workflow.Name,
                engine = workflow.Engine.ToString(),
                risk = risk.ToString()
            }));

            PolicyEvaluation eval = await _policyEngine.EvaluateAsync(
                descriptor.Definition.Name,
                descriptor,
                previewDoc.RootElement,
                cancellationToken: cancellationToken,
                isAwayExecution: isAwayExecution).ConfigureAwait(false);

            if (!eval.IsPermitted)
            {
                DelegatedWorkerOutcome deniedOutcome = eval.Decision switch
                {
                    PolicyDecision.DeniedKillSwitch => DelegatedWorkerOutcome.BlockedKillSwitch,
                    PolicyDecision.DeniedByUser => DelegatedWorkerOutcome.DeniedByUser,
                    _ => DelegatedWorkerOutcome.BlockedPolicy
                };
                Audit("run_workflow", workflow.Engine, wfHash, deniedOutcome, null, 0, 0, 0, risk, eval.ReasonCode, "Negato da PolicyEngine.");
                return new DelegatedWorkflowRunResult(false, deniedOutcome, workflow.Engine, workflow.Id, workflow.Name, null, 0, eval.UserFacingMessage);
            }
        }

        // Build structured payload.
        object? dataObj = payloadData is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null }
            ? payloadData.Value
            : new Dictionary<string, object>();

        var envelope = new
        {
            source = "grail",
            workflow_id = workflow.Id,
            workflow_name = workflow.Name,
            engine = workflow.Engine.ToString(),
            timestamp_utc = _timeProvider.GetUtcNow().ToString("O", CultureInfo.InvariantCulture),
            note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            data = dataObj
        };

        string payloadJson = JsonSerializer.Serialize(envelope);
        byte[] payloadBytes = Encoding.UTF8.GetBytes(payloadJson);
        if (payloadBytes.Length > DelegatedWorkerDefaults.MaxPayloadBytes)
        {
            Audit("run_workflow", workflow.Engine, wfHash, DelegatedWorkerOutcome.InvalidArguments, null, 0, payloadBytes.Length, 0, risk, "PayloadTooLarge", "Payload oltre il limite.");
            return new DelegatedWorkflowRunResult(false, DelegatedWorkerOutcome.InvalidArguments, workflow.Engine, workflow.Id, workflow.Name, null, 0,
                $"I dati da inviare superano il limite massimo di {DelegatedWorkerDefaults.MaxPayloadBytes / 1024} KB.");
        }

        // Guard against leaking known local secrets in outbound payloads (critical for both n8n and Zapier cloud).
        var secretsToGuard = new List<string?>(_secretStore.CollectAllSecrets());
        if (_extraSecretsProvider is not null)
        {
            try
            {
                secretsToGuard.AddRange(_extraSecretsProvider());
            }
            catch
            {
                // Ignore provider errors.
            }
        }

        if (DelegatedWorkerGuards.ContainsAnyKnownSecret(payloadJson, secretsToGuard))
        {
            Audit("run_workflow", workflow.Engine, wfHash, DelegatedWorkerOutcome.BlockedSecretLeak, null, 0, payloadBytes.Length, 0, risk, "SecretInPayloadBlocked", "Rilevato segreto locale nel payload.");
            return new DelegatedWorkflowRunResult(false, DelegatedWorkerOutcome.BlockedSecretLeak, workflow.Engine, workflow.Id, workflow.Name, null, 0,
                "Invio bloccato per sicurezza: il contenuto include una chiave o un segreto salvato in Grail.");
        }

        // Resolve target URI and auth headers strictly by engine.
        Uri targetUri;
        string? n8nSecret = null;
        string? timestampUnix = null;

        if (workflow.Engine == DelegatedWorkerEngine.N8nLocal)
        {
            string? n8nErr = null;
            if (string.IsNullOrWhiteSpace(workflow.N8nWebhookPath) ||
                !DelegatedWorkerGuards.TryBuildN8nWebhookUri(current.N8nPort, workflow.N8nWebhookPath, out Uri? parsedN8n, out n8nErr))
            {
                Audit("run_workflow", workflow.Engine, wfHash, DelegatedWorkerOutcome.InvalidConfiguration, null, 0, payloadBytes.Length, 0, risk, "InvalidN8nWebhook", "Percorso webhook n8n non valido.");
                return new DelegatedWorkflowRunResult(false, DelegatedWorkerOutcome.InvalidConfiguration, workflow.Engine, workflow.Id, workflow.Name, null, 0,
                    n8nErr ?? "Percorso webhook n8n non configurato.");
            }

            targetUri = parsedN8n!;
            n8nSecret = _secretStore.GetOrCreateN8nWebhookSecret();
            timestampUnix = _timeProvider.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            string? zapierUrl = _secretStore.GetZapierWebhookUrl(workflow.Id);
            if (!DelegatedWorkerGuards.TryValidateZapierWebhookUrl(zapierUrl, out Uri? parsedZapier, out string? zapErr))
            {
                Audit("run_workflow", workflow.Engine, wfHash, DelegatedWorkerOutcome.InvalidConfiguration, null, 0, payloadBytes.Length, 0, risk, "InvalidZapierUrl", "URL Zapier mancante o non valido.");
                return new DelegatedWorkflowRunResult(false, DelegatedWorkerOutcome.InvalidConfiguration, workflow.Engine, workflow.Id, workflow.Name, null, 0,
                    zapErr ?? "URL Catch Hook Zapier mancante. Configuralo in Impostazioni → 17. Operaio delegato.");
            }

            targetUri = parsedZapier!;
        }

        var sw = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(DelegatedWorkerDefaults.DefaultTimeoutSeconds));

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, targetUri)
            {
                Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
            };

            if (workflow.Engine == DelegatedWorkerEngine.N8nLocal && n8nSecret is not null && timestampUnix is not null)
            {
                request.Headers.TryAddWithoutValidation(DelegatedWorkerDefaults.WebhookSecretHeaderName, n8nSecret);
                request.Headers.TryAddWithoutValidation(DelegatedWorkerDefaults.WebhookTimestampHeaderName, timestampUnix);
                request.Headers.TryAddWithoutValidation(
                    DelegatedWorkerDefaults.WebhookSignatureHeaderName,
                    DelegatedWorkerGuards.ComputeHmacSha256Signature(n8nSecret, timestampUnix, payloadJson));
            }

            using HttpResponseMessage response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);
            sw.Stop();

            int statusCode = (int)response.StatusCode;
            (string rawBody, int responseBytes, bool truncated) = await ReadBoundedResponseAsync(response.Content, DelegatedWorkerDefaults.MaxResponseBytes, timeoutCts.Token).ConfigureAwait(false);
            string sanitizedBody = SanitizeUntrustedResponse(rawBody, secretsToGuard, truncated);

            if (response.IsSuccessStatusCode)
            {
                Audit("run_workflow", workflow.Engine, wfHash, DelegatedWorkerOutcome.Succeeded, statusCode, (int)sw.ElapsedMilliseconds, payloadBytes.Length, responseBytes, risk, "WebhookAccepted", $"HTTP {statusCode}");
                return new DelegatedWorkflowRunResult(
                    IsSuccess: true,
                    Outcome: DelegatedWorkerOutcome.Succeeded,
                    Engine: workflow.Engine,
                    WorkflowId: workflow.Id,
                    WorkflowName: workflow.Name,
                    HttpStatusCode: statusCode,
                    DurationMs: (int)sw.ElapsedMilliseconds,
                    Message: $"Flusso \"{workflow.Name}\" delegato con successo a {FormatEngineLabel(workflow.Engine)} (HTTP {statusCode}, {(int)sw.ElapsedMilliseconds} ms).",
                    UntrustedResponseText: sanitizedBody);
            }

            string hint = workflow.Engine == DelegatedWorkerEngine.N8nLocal && statusCode == 404
                ? " Verifica che il workflow sia attivato (Active) in n8n e che il percorso webhook corrisponda."
                : workflow.Engine == DelegatedWorkerEngine.N8nLocal && statusCode is 401 or 403
                    ? $" Verifica la credenziale Header Auth '{DelegatedWorkerDefaults.WebhookSecretHeaderName}' in n8n."
                    : string.Empty;

            Audit("run_workflow", workflow.Engine, wfHash, DelegatedWorkerOutcome.HttpError, statusCode, (int)sw.ElapsedMilliseconds, payloadBytes.Length, responseBytes, risk, $"Http{statusCode}", $"HTTP {statusCode}");
            return new DelegatedWorkflowRunResult(
                IsSuccess: false,
                Outcome: DelegatedWorkerOutcome.HttpError,
                Engine: workflow.Engine,
                WorkflowId: workflow.Id,
                WorkflowName: workflow.Name,
                HttpStatusCode: statusCode,
                DurationMs: (int)sw.ElapsedMilliseconds,
                Message: $"{FormatEngineLabel(workflow.Engine)} ha risposto con errore HTTP {statusCode}.{hint}",
                UntrustedResponseText: sanitizedBody);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            Audit("run_workflow", workflow.Engine, wfHash, DelegatedWorkerOutcome.Timeout, null, (int)sw.ElapsedMilliseconds, payloadBytes.Length, 0, risk, "WebhookTimeout", "Timeout risposta motore.");
            return new DelegatedWorkflowRunResult(false, DelegatedWorkerOutcome.Timeout, workflow.Engine, workflow.Id, workflow.Name, null, (int)sw.ElapsedMilliseconds,
                $"{FormatEngineLabel(workflow.Engine)} non ha risposto entro {DelegatedWorkerDefaults.DefaultTimeoutSeconds} secondi.");
        }
        catch (HttpRequestException)
        {
            sw.Stop();
            string unreachableMsg = workflow.Engine == DelegatedWorkerEngine.N8nLocal
                ? $"n8n locale non risponde su 127.0.0.1:{current.N8nPort}. Verifica che sia installato e avviato in Impostazioni → 17. Operaio delegato."
                : "Impossibile contattare Zapier (hooks.zapier.com). Verifica la connessione internet e l'URL del Catch Hook.";

            Audit("run_workflow", workflow.Engine, wfHash, DelegatedWorkerOutcome.Unreachable, null, (int)sw.ElapsedMilliseconds, payloadBytes.Length, 0, risk, "EngineUnreachable", "Motore non raggiungibile.");
            return new DelegatedWorkflowRunResult(false, DelegatedWorkerOutcome.Unreachable, workflow.Engine, workflow.Id, workflow.Name, null, (int)sw.ElapsedMilliseconds,
                unreachableMsg);
        }
        catch (Exception ex)
        {
            sw.Stop();
            Audit("run_workflow", workflow.Engine, wfHash, DelegatedWorkerOutcome.Failed, null, (int)sw.ElapsedMilliseconds, payloadBytes.Length, 0, risk, "UnexpectedError", ex.GetType().Name);
            return new DelegatedWorkflowRunResult(false, DelegatedWorkerOutcome.Failed, workflow.Engine, workflow.Id, workflow.Name, null, (int)sw.ElapsedMilliseconds,
                $"Errore imprevisto durante la delega: {SecretRedactor.RedactMultiple(ex.Message, [.. secretsToGuard])}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _n8nRuntime.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // Ignore shutdown teardown errors.
        }
    }

    private DelegatedWorkerSettings UpdateSettings(Func<DelegatedWorkerSettings, DelegatedWorkerSettings> mutator)
    {
        lock (_gate)
        {
            _settings = _configStore.Save(mutator(_settings));
            return _settings;
        }
    }

    private bool IsKillSwitchEngaged() =>
        _killSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() == true);

    private DelegatedWorkerStatusSnapshot BuildStatusSnapshot(DelegatedWorkerSettings current, N8nEnvironmentStatus env)
    {
        bool kill = IsKillSwitchEngaged();
        IReadOnlyList<DelegatedWorkflowDefinition> all = current.Workflows ?? [];
        int activeCount = all.Count(w => w.Engine == current.ActiveEngine);
        bool hasSecret = _secretStore.HasN8nWebhookSecret();

        DelegatedWorkerReadinessState readiness;
        string badge;
        string summary;

        if (kill)
        {
            readiness = DelegatedWorkerReadinessState.BlockedByKillSwitch;
            badge = "Bloccato (Stop emergenza)";
            summary = "Stop emergenza attivo: nessuna automazione può essere avviata o eseguita.";
        }
        else if (!current.Enabled)
        {
            readiness = DelegatedWorkerReadinessState.Disabled;
            badge = "Disattivato";
            summary = "L'operaio delegato è spento. Attiva il toggle sopra per abilitarlo subito.";
        }
        else if (current.ActiveEngine == DelegatedWorkerEngine.N8nLocal)
        {
            if (env.IsHealthy)
            {
                readiness = DelegatedWorkerReadinessState.N8nReady;
                badge = "n8n locale attivo";
                summary = env.HonestSummary;
            }
            else if (!env.NodeInstalled)
            {
                readiness = DelegatedWorkerReadinessState.MissingNode;
                badge = "Manca Node.js";
                summary = env.HonestSummary;
            }
            else if (!env.N8nInstalled)
            {
                readiness = DelegatedWorkerReadinessState.MissingN8n;
                badge = "n8n non installato";
                summary = env.HonestSummary;
            }
            else
            {
                readiness = DelegatedWorkerReadinessState.N8nStopped;
                badge = "n8n spento";
                summary = env.HonestSummary;
            }
        }
        else
        {
            if (activeCount > 0)
            {
                readiness = DelegatedWorkerReadinessState.ZapierReady;
                badge = "Zapier pronto";
                summary = $"Motore Zapier cloud selezionato con {activeCount} fluss{(activeCount == 1 ? "o" : "i")} configurat{(activeCount == 1 ? "o" : "i")}.";
            }
            else
            {
                readiness = DelegatedWorkerReadinessState.ZapierNoWorkflows;
                badge = "Zapier senza flussi";
                summary = "Zapier cloud è attivo ma non hai ancora aggiunto nessun Catch Hook. Aggiungi un flusso o un esempio qui sotto.";
            }
        }

        string notice = current.ActiveEngine == DelegatedWorkerEngine.N8nLocal
            ? DelegatedWorkerDefaults.N8nHonestNoticeIt
            : DelegatedWorkerDefaults.ZapierHonestNoticeIt;

        return new DelegatedWorkerStatusSnapshot(
            Enabled: current.Enabled,
            ActiveEngine: current.ActiveEngine,
            ReadinessState: readiness,
            IsKillSwitchEngaged: kill,
            ConfiguredWorkflowCount: all.Count,
            ActiveEngineWorkflowCount: activeCount,
            HasN8nWebhookSecret: hasSecret,
            N8nStatus: env,
            BadgeText: badge,
            HonestSummary: summary,
            EngineNotice: notice,
            CheckedUtc: _timeProvider.GetUtcNow());
    }

    private void PublishSnapshot(DelegatedWorkerStatusSnapshot snapshot)
    {
        lock (_gate)
        {
            _lastSnapshot = snapshot;
        }

        StatusChanged?.Invoke(this, snapshot);
    }

    private async Task<bool> ProbeHealthEndpointAsync(Uri healthUri, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, healthUri);
            using HttpResponseMessage resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private static DelegatedWorkflowDefinition? FindWorkflow(IReadOnlyList<DelegatedWorkflowDefinition> list, string idOrName)
    {
        foreach (DelegatedWorkflowDefinition wf in list)
        {
            if (string.Equals(wf.Id, idOrName, StringComparison.OrdinalIgnoreCase))
            {
                return wf;
            }
        }

        foreach (DelegatedWorkflowDefinition wf in list)
        {
            if (string.Equals(wf.Name, idOrName, StringComparison.OrdinalIgnoreCase))
            {
                return wf;
            }
        }

        return null;
    }

    private static async Task<(string Text, int BytesRead, bool Truncated)> ReadBoundedResponseAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        await using Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        byte[] buffer = new byte[Math.Min(4096, maxBytes)];
        using var ms = new MemoryStream();
        int total = 0;
        bool truncated = false;

        while (true)
        {
            int toRead = Math.Min(buffer.Length, maxBytes - total + 1);
            int read = await stream.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (total + read > maxBytes)
            {
                int keep = maxBytes - total;
                if (keep > 0)
                {
                    ms.Write(buffer, 0, keep);
                    total += keep;
                }

                truncated = true;
                break;
            }

            ms.Write(buffer, 0, read);
            total += read;
        }

        return (Encoding.UTF8.GetString(ms.ToArray()), total, truncated);
    }

    private static string SanitizeUntrustedResponse(string rawBody, IEnumerable<string?> secrets, bool truncated)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return "[Risposta vuota dal motore esterno]";
        }

        string redacted = SecretRedactor.RedactMultiple(rawBody, secrets.ToArray());
        SanitizedToolOutput sanitized = ToolOutputSanitizer.Sanitize(redacted, activeApiKey: null, maxChars: 2400);
        string suffix = truncated || sanitized.WasTruncated ? " [troncato]" : string.Empty;
        return $"[DATI NON FIDATI DAL MOTORE ESTERNO]{Environment.NewLine}{sanitized.Text}{suffix}";
    }

    private void Audit(
        string operation,
        DelegatedWorkerEngine engine,
        string? workflowIdHash,
        DelegatedWorkerOutcome outcome,
        int? httpStatusCode,
        int durationMs,
        int payloadBytes,
        int responseBytes,
        ToolRiskLevel riskLevel,
        string reasonCode,
        string summary)
    {
        if (_auditSink is null)
        {
            return;
        }

        string safeSummary = SecretRedactor.Redact(summary ?? string.Empty, null);
        if (safeSummary.Length > DelegatedWorkerDefaults.MaxAuditSummaryChars)
        {
            safeSummary = safeSummary[..DelegatedWorkerDefaults.MaxAuditSummaryChars];
        }

        try
        {
            _auditSink.RecordDelegatedWorkerAudit(
                operation,
                engine.ToString(),
                workflowIdHash,
                outcome.ToString(),
                httpStatusCode,
                Math.Max(0, durationMs),
                Math.Max(0, payloadBytes),
                Math.Max(0, responseBytes),
                riskLevel.ToString(),
                reasonCode,
                safeSummary);
        }
        catch
        {
            // Never fail workflow execution on audit sink error.
        }
    }

    private static string FormatEngineLabel(DelegatedWorkerEngine engine) =>
        engine == DelegatedWorkerEngine.N8nLocal ? "n8n locale" : "Zapier cloud";

    private sealed class PolicyDescriptorTool(string name, string description, ToolRiskLevel riskLevel) : IAgentTool
    {
        private static readonly JsonElement EmptySchema = JsonDocument.Parse("""{"type":"object","properties":{}}""").RootElement.Clone();

        public ToolDefinition Definition { get; } = new(name, description, riskLevel, EmptySchema);

        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Policy descriptor only.");
    }
}
