using System.Text.Json;
using Grail.Core.Autonomy;
using Grail.Core.Security;
using Grail.Core.Tools;

namespace Grail.Core.Policy;

public enum PolicyDecision
{
    Allowed,
    ApprovedByUser,
    DeniedByUser,
    DeniedNoConfirmationHandler,
    DeniedKillSwitch,
    DeniedToolNotAllowed,
    DeniedByPolicy
}

public sealed record ToolConfirmationRequest(
    string ToolName,
    string Description,
    ToolRiskLevel RiskLevel,
    string ArgumentsPreview);

public interface IActionConfirmationHandler
{
    Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default);
}

public sealed record PolicyEvaluation(
    bool IsPermitted,
    PolicyDecision Decision,
    ToolRiskLevel RiskLevel,
    string ReasonCode,
    string UserFacingMessage);

/// <summary>
/// Enforces fail-closed risk-based execution policy and global kill switch checks before any tool runs.
/// </summary>
public sealed class PolicyEngine(
    KillSwitch killSwitch,
    IActionConfirmationHandler? confirmationHandler = null,
    ISafeAutonomyPolicyHook? autonomyHook = null)
{
    public KillSwitch KillSwitch { get; } = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
    private readonly IActionConfirmationHandler? _confirmationHandler = confirmationHandler;
    private readonly ISafeAutonomyPolicyHook? _autonomyHook = autonomyHook;

    public async Task<PolicyEvaluation> EvaluateAsync(
        string requestedToolName,
        IAgentTool? resolvedTool,
        JsonElement arguments,
        string? activeApiKey = null,
        CancellationToken cancellationToken = default,
        bool isAwayExecution = false)
    {
        ToolRiskLevel riskLevel = resolvedTool?.Definition.RiskLevel ?? ToolRiskLevel.DestructiveOrAdmin;

        if (KillSwitch.IsEngaged)
        {
            return new PolicyEvaluation(
                IsPermitted: false,
                Decision: PolicyDecision.DeniedKillSwitch,
                RiskLevel: riskLevel,
                ReasonCode: "KillSwitchActive",
                UserFacingMessage: "Azione bloccata dal kill switch globale.");
        }

        if (resolvedTool is null)
        {
            return new PolicyEvaluation(
                IsPermitted: false,
                Decision: PolicyDecision.DeniedToolNotAllowed,
                RiskLevel: ToolRiskLevel.DestructiveOrAdmin,
                ReasonCode: "ToolNotInRegistry",
                UserFacingMessage: "Strumento non consentito.");
        }

        if (riskLevel == ToolRiskLevel.ReadOnly)
        {
            return new PolicyEvaluation(
                IsPermitted: true,
                Decision: PolicyDecision.Allowed,
                RiskLevel: riskLevel,
                ReasonCode: "ReadOnlyAutoAllowed",
                UserFacingMessage: "OK");
        }

        if (resolvedTool is IConditionalConfirmationTool conditionalTool &&
            !conditionalTool.RequiresConfirmation(arguments, out string bypassReasonCode))
        {
            string safeReason = string.IsNullOrWhiteSpace(bypassReasonCode)
                ? "ConditionalNoConfirmationAllowed"
                : bypassReasonCode.Trim();
            return new PolicyEvaluation(
                IsPermitted: true,
                Decision: PolicyDecision.Allowed,
                RiskLevel: riskLevel,
                ReasonCode: safeReason,
                UserFacingMessage: "OK");
        }

        if (_autonomyHook is not null)
        {
            AutonomyDecisionResult autonomyDecision = _autonomyHook.EvaluateTool(
                requestedToolName,
                resolvedTool,
                arguments,
                isAwayExecution);

            if (autonomyDecision.Action == AutonomyPolicyAction.Deny)
            {
                return new PolicyEvaluation(
                    IsPermitted: false,
                    Decision: PolicyDecision.DeniedByPolicy,
                    RiskLevel: riskLevel,
                    ReasonCode: autonomyDecision.ReasonCode,
                    UserFacingMessage: autonomyDecision.UserFacingMessage ?? "Azione bloccata dalle regole di autonomia sicura.");
            }

            if (autonomyDecision.Action == AutonomyPolicyAction.AutoAllow &&
                riskLevel == ToolRiskLevel.ReversibleWrite)
            {
                return new PolicyEvaluation(
                    IsPermitted: true,
                    Decision: PolicyDecision.Allowed,
                    RiskLevel: riskLevel,
                    ReasonCode: autonomyDecision.ReasonCode,
                    UserFacingMessage: "OK");
            }
        }

        if (_confirmationHandler is null)
        {
            return new PolicyEvaluation(
                IsPermitted: false,
                Decision: PolicyDecision.DeniedNoConfirmationHandler,
                RiskLevel: riskLevel,
                ReasonCode: "NoConfirmationHandler",
                UserFacingMessage: "Azione rischiosa bloccata: nessun gestore di conferma configurato.");
        }

        string rawArgs = arguments.ValueKind == JsonValueKind.Undefined ? "{}" : arguments.GetRawText();
        string safePreview = ToolOutputSanitizer.Sanitize(rawArgs, activeApiKey, maxChars: 300).Text;
        var request = new ToolConfirmationRequest(
            resolvedTool.Definition.Name,
            resolvedTool.Definition.Description,
            riskLevel,
            safePreview);

        bool approved = await _confirmationHandler.ConfirmAsync(request, cancellationToken).ConfigureAwait(false);

        if (KillSwitch.IsEngaged)
        {
            return new PolicyEvaluation(
                IsPermitted: false,
                Decision: PolicyDecision.DeniedKillSwitch,
                RiskLevel: riskLevel,
                ReasonCode: "KillSwitchEngagedDuringConfirmation",
                UserFacingMessage: "Azione bloccata dal kill switch globale.");
        }

        return approved
            ? new PolicyEvaluation(
                IsPermitted: true,
                Decision: PolicyDecision.ApprovedByUser,
                RiskLevel: riskLevel,
                ReasonCode: "UserConfirmed",
                UserFacingMessage: "OK")
            : new PolicyEvaluation(
                IsPermitted: false,
                Decision: PolicyDecision.DeniedByUser,
                RiskLevel: riskLevel,
                ReasonCode: "UserRejected",
                UserFacingMessage: $"Azione rischiosa '{resolvedTool.Definition.Name}' rifiutata dall'utente.");
    }
}

