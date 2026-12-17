using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Storage;
using Grail.Core.Tools;

namespace Grail.Core.Antigravity;

/// <summary>
/// Orchestrates strict, opt-in Antigravity CLI (agy) code-task execution with:
/// - explicit executable & workspace allowlist (no free shell),
/// - project-directory confinement,
/// - mandatory local confirmation via PolicyEngine (fail-closed),
/// - global KillSwitch (in-process + optional cross-process) killing the entire process tree,
/// - timeout with process-tree termination,
/// - redacted & truncated output,
/// - metadata-only SQLite audit logging.
/// </summary>
public sealed partial class AntigravityCliService
{
    public const string ToolName = "run_antigravity_cli";

    private static readonly IAgentTool ConfirmationDescriptorTool = new SyntheticConfirmationTool();

    private readonly AntigravityCliConfigStore _configStore;
    private readonly AntigravityWorkspaceGuard _guard;
    private readonly IAntigravityProcessRunner _runner;
    private readonly PolicyEngine _policyEngine;
    private readonly SqliteChatStore _store;
    private readonly SharedKillSwitchState? _sharedKillSwitch;
    private readonly Func<string?>? _activeApiKeyProvider;
    private readonly object _activeRunLock = new();
    private CancellationTokenSource? _activeRunCts;

    public event EventHandler<AntigravityProgressUpdate>? ProgressChanged;

    public bool HasActiveRun
    {
        get
        {
            lock (_activeRunLock)
            {
                return _activeRunCts is not null;
            }
        }
    }

    public AntigravityCliService(
        AntigravityCliConfigStore configStore,
        IAntigravityProcessRunner runner,
        PolicyEngine policyEngine,
        SqliteChatStore store,
        AntigravityWorkspaceGuard? guard = null,
        SharedKillSwitchState? sharedKillSwitch = null,
        Func<string?>? activeApiKeyProvider = null)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _policyEngine = policyEngine ?? throw new ArgumentNullException(nameof(policyEngine));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _guard = guard ?? new AntigravityWorkspaceGuard();
        _sharedKillSwitch = sharedKillSwitch;
        _activeApiKeyProvider = activeApiKeyProvider;
    }

    public AntigravityCliSettings LoadSettings() => _configStore.LoadSettings();

    public AntigravityCliSettings SaveSettings(AntigravityCliSettings settings) => _configStore.SaveSettings(settings);

    public IReadOnlyList<AntigravityCliAuditEntry> GetRecentAuditEntries(int limit = 20) =>
        _store.GetRecentAntigravityCliAuditEntries(limit);

    public bool CancelActiveRun()
    {
        CancellationTokenSource? cts;
        lock (_activeRunLock)
        {
            cts = _activeRunCts;
        }

        if (cts is null)
        {
            return false;
        }

        try
        {
            cts.Cancel();
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    public static string ResolveChatWorkspace(AntigravityCliSettings settings, string? requestedWorkspace = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string requested = (requestedWorkspace ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(requested))
        {
            return requested;
        }

        string chatDefault = (settings.ChatDefaultWorkspace ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(chatDefault))
        {
            return chatDefault;
        }

        return settings.EffectiveAllowedWorkspaces.FirstOrDefault() ?? string.Empty;
    }

    public static string EnsureDefaultChatWorkspace(string? customPath = null)
    {
        string target = string.IsNullOrWhiteSpace(customPath)
            ? AntigravityCliConfigStore.GetDefaultChatWorkspacePath()
            : customPath.Trim();

        if (!Path.IsPathFullyQualified(target) || target.Any(char.IsControl))
        {
            throw new ArgumentException("Il percorso della cartella chat AGY deve essere assoluto e valido.", nameof(customPath));
        }

        string fullPath = Path.GetFullPath(target);
        Directory.CreateDirectory(fullPath);
        return fullPath;
    }

    /// <summary>
    /// Full entry point (used by UI and direct callers): enforces KillSwitch, allowlists,
    /// AND mandatory local confirmation via PolicyEngine before every launch.
    /// </summary>
    public Task<AntigravityCliResult> RunTaskAsync(
        AntigravityCliRequest request,
        CancellationToken cancellationToken = default,
        IProgress<AntigravityProgressUpdate>? progress = null) =>
        ExecuteInternalAsync(request, requireLocalConfirmation: true, cancellationToken, progress);

    /// <summary>
    /// Entry point for RunAntigravityCliTool when already approved by PolicyEngine (DestructiveOrAdmin).
    /// Still enforces KillSwitch, opt-in flag, executable/workspace allowlists, timeout, redaction, and audit.
    /// </summary>
    public Task<AntigravityCliResult> RunAfterPolicyApprovalAsync(
        AntigravityCliRequest request,
        CancellationToken cancellationToken = default,
        IProgress<AntigravityProgressUpdate>? progress = null) =>
        ExecuteInternalAsync(request, requireLocalConfirmation: false, cancellationToken, progress);

    private async Task<AntigravityCliResult> ExecuteInternalAsync(
        AntigravityCliRequest request,
        bool requireLocalConfirmation,
        CancellationToken cancellationToken,
        IProgress<AntigravityProgressUpdate>? progress)
    {
        ArgumentNullException.ThrowIfNull(request);

        string trigger = NormalizeTrigger(request.TriggerSource);
        string modeLabel = Enum.IsDefined(request.Mode) ? request.Mode.ToString().ToLowerInvariant() : "invalid";
        string workspaceName = ExtractSafeBasename(request.WorkspacePath);

        AntigravityCliSettings settings = _configStore.LoadSettings();
        string executableName = ExtractSafeBasename(settings.ExecutablePath);

        if (IsKillSwitchEngaged())
        {
            return RecordAndFail(
                trigger,
                modeLabel,
                workspaceName,
                executableName,
                AntigravityCliOutcome.BlockedKillSwitch,
                "Esecuzione Antigravity CLI bloccata dal kill switch globale.");
        }

        if (!settings.Enabled)
        {
            return RecordAndFail(
                trigger,
                modeLabel,
                workspaceName,
                executableName,
                AntigravityCliOutcome.BlockedDisabled,
                "Antigravity CLI (agy) è disattivata (opt-in richiesto nelle impostazioni).");
        }

        AntigravityValidationResult validation = _guard.Validate(settings, request);
        if (!validation.IsValid)
        {
            return RecordAndFail(
                trigger,
                modeLabel,
                workspaceName,
                executableName,
                validation.FailureOutcome,
                validation.ErrorMessage ?? "Richiesta Antigravity CLI non valida.");
        }

        string safeWorkspaceName = ExtractSafeBasename(validation.CanonicalWorkspaceRoot);
        string safeExecutableName = ExtractSafeBasename(validation.CanonicalExecutablePath);
        string? activeApiKey = TryResolveActiveApiKey();

        int effectiveTimeoutSeconds = request.TimeoutSeconds is int requestedTimeout
            ? Math.Clamp(requestedTimeout, AntigravityCliDefaults.MinTimeoutSeconds, settings.DefaultTimeoutSeconds)
            : settings.DefaultTimeoutSeconds;

        string cliModeLabel = request.Mode == AntigravityTaskMode.Ask ? "plan" : "accept-edits";

        if (requireLocalConfirmation)
        {
            EmitProgress(progress, new AntigravityProgressUpdate(
                Phase: "awaiting_confirmation",
                Message: "In attesa della tua conferma prima di avviare AGY...",
                WorkspaceName: safeWorkspaceName,
                Mode: cliModeLabel,
                TimeoutSeconds: effectiveTimeoutSeconds,
                IsRunning: false));

            string confirmationPayloadJson = JsonSerializer.Serialize(new
            {
                executable = safeExecutableName,
                workspace = safeWorkspaceName,
                subdirectory = string.IsNullOrWhiteSpace(request.WorkingSubdirectory) ? null : request.WorkingSubdirectory.Trim(),
                mode = modeLabel,
                timeout_seconds = effectiveTimeoutSeconds,
                prompt_preview = ToolOutputSanitizer.Sanitize(validation.SanitizedPrompt, activeApiKey, maxChars: 140).Text
            });

            using JsonDocument previewDoc = JsonDocument.Parse(confirmationPayloadJson);
            PolicyEvaluation evaluation = await _policyEngine
                .EvaluateAsync(ToolName, ConfirmationDescriptorTool, previewDoc.RootElement, activeApiKey, cancellationToken)
                .ConfigureAwait(false);

            _store.AppendPolicyAuditEntry(
                conversationId: null,
                toolName: ToolName,
                riskLevel: ToolRiskLevel.DestructiveOrAdmin,
                decision: evaluation.Decision.ToString(),
                reasonCode: evaluation.ReasonCode);

            if (!evaluation.IsPermitted)
            {
                AntigravityCliOutcome outcome = evaluation.Decision switch
                {
                    PolicyDecision.DeniedKillSwitch => AntigravityCliOutcome.BlockedKillSwitch,
                    PolicyDecision.DeniedNoConfirmationHandler => AntigravityCliOutcome.BlockedNoConfirmationHandler,
                    _ => AntigravityCliOutcome.BlockedConfirmationDenied
                };

                return RecordAndFail(
                    trigger,
                    modeLabel,
                    safeWorkspaceName,
                    safeExecutableName,
                    outcome,
                    evaluation.UserFacingMessage);
            }
        }

        if (IsKillSwitchEngaged())
        {
            return RecordAndFail(
                trigger,
                modeLabel,
                safeWorkspaceName,
                safeExecutableName,
                AntigravityCliOutcome.BlockedKillSwitch,
                "Esecuzione Antigravity CLI bloccata dal kill switch globale prima dell'avvio.");
        }

        var elapsed = Stopwatch.StartNew();
        long lastOutputTick = 0;

        void HandleOutputChunk(AntigravityProcessOutputChunk chunk)
        {
            if (string.IsNullOrEmpty(chunk.Text))
            {
                return;
            }

            string scrubbed = PemPrivateKeyRegex().Replace(chunk.Text, SecretRedactor.Placeholder);
            string safeChunk = ToolOutputSanitizer.Sanitize(scrubbed, activeApiKey, maxChars: 1200).Text;
            if (string.IsNullOrEmpty(safeChunk))
            {
                return;
            }

            Volatile.Write(ref lastOutputTick, elapsed.ElapsedMilliseconds);
            int secs = (int)elapsed.Elapsed.TotalSeconds;
            EmitProgress(progress, new AntigravityProgressUpdate(
                Phase: "output",
                Message: $"AGY sta rispondendo ({secs}s / {effectiveTimeoutSeconds}s) — modalità {cliModeLabel} · {safeWorkspaceName}",
                OutputChunk: safeChunk,
                IsErrorChunk: chunk.IsError,
                WorkspaceName: safeWorkspaceName,
                Mode: cliModeLabel,
                ElapsedSeconds: secs,
                TimeoutSeconds: effectiveTimeoutSeconds,
                IsRunning: true));
        }

        var spec = new AntigravityProcessSpec(
            ExecutablePath: validation.CanonicalExecutablePath!,
            WorkingDirectory: validation.CanonicalWorkingDirectory!,
            Arguments: validation.Arguments,
            Timeout: TimeSpan.FromSeconds(effectiveTimeoutSeconds),
            MaxCaptureBytes: AntigravityCliDefaults.MaxCaptureBytes,
            OnOutput: HandleOutputChunk);

        using var runCancelCts = new CancellationTokenSource();
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            runCancelCts.Token,
            _policyEngine.KillSwitch.Token);
        using var heartbeatCts = new CancellationTokenSource();

        lock (_activeRunLock)
        {
            _activeRunCts = runCancelCts;
        }

        EmitProgress(progress, new AntigravityProgressUpdate(
            Phase: "starting",
            Message: $"AGY avviato ({cliModeLabel}) in {safeWorkspaceName} (limite {effectiveTimeoutSeconds}s)...",
            WorkspaceName: safeWorkspaceName,
            Mode: cliModeLabel,
            ElapsedSeconds: 0,
            TimeoutSeconds: effectiveTimeoutSeconds,
            IsRunning: true));

        Task heartbeatTask = RunHeartbeatAsync(
            elapsed,
            () => Volatile.Read(ref lastOutputTick),
            safeWorkspaceName,
            cliModeLabel,
            effectiveTimeoutSeconds,
            progress,
            heartbeatCts.Token);

        AntigravityProcessRunResult runResult;
        try
        {
            runResult = await _runner.RunAsync(spec, linkedCts.Token).ConfigureAwait(false);
        }
        finally
        {
            heartbeatCts.Cancel();
            lock (_activeRunLock)
            {
                if (ReferenceEquals(_activeRunCts, runCancelCts))
                {
                    _activeRunCts = null;
                }
            }

            try
            {
                await heartbeatTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected when process finishes.
            }
        }

        string combinedRaw = CombineStreams(runResult.StandardOutput, runResult.StandardError);
        string pemScrubbed = PemPrivateKeyRegex().Replace(combinedRaw, SecretRedactor.Placeholder);
        SanitizedToolOutput sanitized = ToolOutputSanitizer.Sanitize(pemScrubbed, activeApiKey, settings.MaxOutputChars);

        if (!string.IsNullOrWhiteSpace(runResult.StartError))
        {
            string safeErr = ToolOutputSanitizer.Sanitize(runResult.StartError, activeApiKey, maxChars: 400).Text;
            _store.AppendAntigravityCliAuditEntry(
                trigger,
                modeLabel,
                safeWorkspaceName,
                safeExecutableName,
                nameof(AntigravityCliOutcome.FailedStart),
                exitCode: null,
                runResult.DurationMs,
                sanitized.WasTruncated,
                sanitized.OriginalLength,
                "StartFailed");

            EmitProgress(progress, new AntigravityProgressUpdate(
                Phase: "failed",
                Message: safeErr,
                WorkspaceName: safeWorkspaceName,
                Mode: cliModeLabel,
                IsRunning: false));

            return new AntigravityCliResult(
                IsSuccess: false,
                Outcome: AntigravityCliOutcome.FailedStart,
                ExitCode: null,
                Output: sanitized.Text,
                WasTruncated: sanitized.WasTruncated,
                OriginalOutputLength: sanitized.OriginalLength,
                DurationMs: runResult.DurationMs,
                WorkspaceName: safeWorkspaceName,
                ErrorMessage: safeErr);
        }

        if (runResult.Cancelled || IsKillSwitchEngaged())
        {
            bool byKillSwitch = IsKillSwitchEngaged();
            AntigravityCliOutcome cancelOutcome = byKillSwitch
                ? AntigravityCliOutcome.CancelledByKillSwitch
                : AntigravityCliOutcome.CancelledByUser;
            string auditSummary = byKillSwitch ? "KilledByKillSwitch" : "CancelledByUser";
            string cancelMessage = byKillSwitch
                ? "Processo Antigravity CLI (e relativo albero processi) interrotto dal kill switch globale."
                : "Esecuzione AGY annullata dall'utente: processo terminato in modo pulito.";

            _store.AppendAntigravityCliAuditEntry(
                trigger,
                modeLabel,
                safeWorkspaceName,
                safeExecutableName,
                cancelOutcome.ToString(),
                exitCode: null,
                runResult.DurationMs,
                sanitized.WasTruncated,
                sanitized.OriginalLength,
                auditSummary);

            EmitProgress(progress, new AntigravityProgressUpdate(
                Phase: "cancelled",
                Message: cancelMessage,
                WorkspaceName: safeWorkspaceName,
                Mode: cliModeLabel,
                IsRunning: false));

            return new AntigravityCliResult(
                IsSuccess: false,
                Outcome: cancelOutcome,
                ExitCode: null,
                Output: sanitized.Text,
                WasTruncated: sanitized.WasTruncated,
                OriginalOutputLength: sanitized.OriginalLength,
                DurationMs: runResult.DurationMs,
                WorkspaceName: safeWorkspaceName,
                ErrorMessage: cancelMessage);
        }

        if (runResult.TimedOut)
        {
            _store.AppendAntigravityCliAuditEntry(
                trigger,
                modeLabel,
                safeWorkspaceName,
                safeExecutableName,
                nameof(AntigravityCliOutcome.TimedOut),
                exitCode: null,
                runResult.DurationMs,
                sanitized.WasTruncated,
                sanitized.OriginalLength,
                "TimedOutTreeKilled");

            string timeoutMsg = $"Timeout ({effectiveTimeoutSeconds}s) superato: albero processi Antigravity CLI terminato.";
            EmitProgress(progress, new AntigravityProgressUpdate(
                Phase: "timed_out",
                Message: timeoutMsg,
                WorkspaceName: safeWorkspaceName,
                Mode: cliModeLabel,
                IsRunning: false));

            return new AntigravityCliResult(
                IsSuccess: false,
                Outcome: AntigravityCliOutcome.TimedOut,
                ExitCode: null,
                Output: sanitized.Text,
                WasTruncated: sanitized.WasTruncated,
                OriginalOutputLength: sanitized.OriginalLength,
                DurationMs: runResult.DurationMs,
                WorkspaceName: safeWorkspaceName,
                ErrorMessage: timeoutMsg);
        }

        bool succeeded = runResult.ExitCode == 0;
        AntigravityCliOutcome finalOutcome = succeeded
            ? AntigravityCliOutcome.Succeeded
            : AntigravityCliOutcome.FailedProcessError;

        _store.AppendAntigravityCliAuditEntry(
            trigger,
            modeLabel,
            safeWorkspaceName,
            safeExecutableName,
            finalOutcome.ToString(),
            runResult.ExitCode,
            runResult.DurationMs,
            sanitized.WasTruncated,
            sanitized.OriginalLength,
            succeeded ? "OK" : $"ExitCode={runResult.ExitCode}");

        EmitProgress(progress, new AntigravityProgressUpdate(
            Phase: succeeded ? "completed" : "failed",
            Message: succeeded
                ? $"AGY completato in {runResult.DurationMs} ms."
                : $"AGY terminato con errore (codice {runResult.ExitCode}).",
            WorkspaceName: safeWorkspaceName,
            Mode: cliModeLabel,
            IsRunning: false));

        return new AntigravityCliResult(
            IsSuccess: succeeded,
            Outcome: finalOutcome,
            ExitCode: runResult.ExitCode,
            Output: sanitized.Text,
            WasTruncated: sanitized.WasTruncated,
            OriginalOutputLength: sanitized.OriginalLength,
            DurationMs: runResult.DurationMs,
            WorkspaceName: safeWorkspaceName,
            ErrorMessage: succeeded ? null : $"Antigravity CLI terminata con exit code {runResult.ExitCode}.");
    }

    private AntigravityCliResult RecordAndFail(
        string trigger,
        string modeLabel,
        string workspaceName,
        string executableName,
        AntigravityCliOutcome outcome,
        string errorMessage)
    {
        _store.AppendAntigravityCliAuditEntry(
            trigger,
            modeLabel,
            workspaceName,
            executableName,
            outcome.ToString(),
            exitCode: null,
            durationMs: 0,
            wasTruncated: false,
            outputLength: 0,
            summary: outcome.ToString());

        return new AntigravityCliResult(
            IsSuccess: false,
            Outcome: outcome,
            ExitCode: null,
            Output: string.Empty,
            WasTruncated: false,
            OriginalOutputLength: 0,
            DurationMs: 0,
            WorkspaceName: workspaceName,
            ErrorMessage: errorMessage);
    }

    private void EmitProgress(IProgress<AntigravityProgressUpdate>? scoped, AntigravityProgressUpdate update)
    {
        try
        {
            scoped?.Report(update);
        }
        catch
        {
            // Ignore listener errors.
        }

        try
        {
            ProgressChanged?.Invoke(this, update);
        }
        catch
        {
            // Ignore listener errors.
        }
    }

    private async Task RunHeartbeatAsync(
        Stopwatch elapsed,
        Func<long> getLastOutputMs,
        string workspaceName,
        string cliModeLabel,
        int timeoutSeconds,
        IProgress<AntigravityProgressUpdate>? progress,
        CancellationToken stopToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(stopToken).ConfigureAwait(false))
        {
            long nowMs = elapsed.ElapsedMilliseconds;
            if (nowMs - getLastOutputMs() < 1800)
            {
                continue;
            }

            int secs = (int)elapsed.Elapsed.TotalSeconds;
            EmitProgress(progress, new AntigravityProgressUpdate(
                Phase: "working",
                Message: $"AGY sta lavorando ({secs}s / {timeoutSeconds}s) — modalità {cliModeLabel} · {workspaceName}",
                WorkspaceName: workspaceName,
                Mode: cliModeLabel,
                ElapsedSeconds: secs,
                TimeoutSeconds: timeoutSeconds,
                IsRunning: true));
        }
    }

    private bool IsKillSwitchEngaged() =>
        _policyEngine.KillSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() ?? false);

    private string? TryResolveActiveApiKey()
    {
        try
        {
            return _activeApiKeyProvider?.Invoke();
        }
        catch
        {
            return null;
        }
    }

    private static string CombineStreams(string stdout, string stderr)
    {
        if (string.IsNullOrEmpty(stderr))
        {
            return stdout ?? string.Empty;
        }

        if (string.IsNullOrEmpty(stdout))
        {
            return "[stderr]\n" + stderr;
        }

        return $"{stdout.TrimEnd()}\n[stderr]\n{stderr}";
    }

    private static string NormalizeTrigger(string? trigger)
    {
        string trimmed = (trigger ?? string.Empty).Trim().ToLowerInvariant();
        return trimmed is "ui" or "tool" or "mcp" ? trimmed : "direct";
    }

    private static string ExtractSafeBasename(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "none";
        }

        try
        {
            string trimmed = path.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string name = Path.GetFileName(trimmed);
            return string.IsNullOrWhiteSpace(name) ? "root" : name;
        }
        catch
        {
            return "invalid";
        }
    }

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z0-9 ]*PRIVATE KEY-----", RegexOptions.CultureInvariant)]
    private static partial Regex PemPrivateKeyRegex();

    private sealed class SyntheticConfirmationTool : IAgentTool
    {
        public ToolDefinition Definition { get; } = new(
            Name: ToolName,
            Description: "Avvia Antigravity CLI (agy) su un workspace di progetto in allowlist per un compito di codice.",
            RiskLevel: ToolRiskLevel.DestructiveOrAdmin,
            ParametersSchema: JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone());

        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Synthetic descriptor only.");
    }
}
