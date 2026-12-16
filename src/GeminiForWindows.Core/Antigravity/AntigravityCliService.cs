using System.Text.Json;
using System.Text.RegularExpressions;
using GeminiForWindows.Core.Policy;
using GeminiForWindows.Core.Security;
using GeminiForWindows.Core.Storage;
using GeminiForWindows.Core.Tools;

namespace GeminiForWindows.Core.Antigravity;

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

    /// <summary>
    /// Full entry point (used by UI and direct callers): enforces KillSwitch, allowlists,
    /// AND mandatory local confirmation via PolicyEngine before every launch.
    /// </summary>
    public Task<AntigravityCliResult> RunTaskAsync(
        AntigravityCliRequest request,
        CancellationToken cancellationToken = default) =>
        ExecuteInternalAsync(request, requireLocalConfirmation: true, cancellationToken);

    /// <summary>
    /// Entry point for RunAntigravityCliTool when already approved by PolicyEngine (DestructiveOrAdmin).
    /// Still enforces KillSwitch, opt-in flag, executable/workspace allowlists, timeout, redaction, and audit.
    /// </summary>
    public Task<AntigravityCliResult> RunAfterPolicyApprovalAsync(
        AntigravityCliRequest request,
        CancellationToken cancellationToken = default) =>
        ExecuteInternalAsync(request, requireLocalConfirmation: false, cancellationToken);

    private async Task<AntigravityCliResult> ExecuteInternalAsync(
        AntigravityCliRequest request,
        bool requireLocalConfirmation,
        CancellationToken cancellationToken)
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

        if (requireLocalConfirmation)
        {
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

        var spec = new AntigravityProcessSpec(
            ExecutablePath: validation.CanonicalExecutablePath!,
            WorkingDirectory: validation.CanonicalWorkingDirectory!,
            Arguments: validation.Arguments,
            Timeout: TimeSpan.FromSeconds(effectiveTimeoutSeconds),
            MaxCaptureBytes: AntigravityCliDefaults.MaxCaptureBytes);

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _policyEngine.KillSwitch.Token);
        AntigravityProcessRunResult runResult = await _runner.RunAsync(spec, linkedCts.Token).ConfigureAwait(false);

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
            _store.AppendAntigravityCliAuditEntry(
                trigger,
                modeLabel,
                safeWorkspaceName,
                safeExecutableName,
                nameof(AntigravityCliOutcome.CancelledByKillSwitch),
                exitCode: null,
                runResult.DurationMs,
                sanitized.WasTruncated,
                sanitized.OriginalLength,
                "KilledByKillSwitch");

            return new AntigravityCliResult(
                IsSuccess: false,
                Outcome: AntigravityCliOutcome.CancelledByKillSwitch,
                ExitCode: null,
                Output: sanitized.Text,
                WasTruncated: sanitized.WasTruncated,
                OriginalOutputLength: sanitized.OriginalLength,
                DurationMs: runResult.DurationMs,
                WorkspaceName: safeWorkspaceName,
                ErrorMessage: "Processo Antigravity CLI (e relativo albero processi) interrotto dal kill switch globale.");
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

            return new AntigravityCliResult(
                IsSuccess: false,
                Outcome: AntigravityCliOutcome.TimedOut,
                ExitCode: null,
                Output: sanitized.Text,
                WasTruncated: sanitized.WasTruncated,
                OriginalOutputLength: sanitized.OriginalLength,
                DurationMs: runResult.DurationMs,
                WorkspaceName: safeWorkspaceName,
                ErrorMessage: $"Timeout ({effectiveTimeoutSeconds}s) superato: albero processi Antigravity CLI terminato.");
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
