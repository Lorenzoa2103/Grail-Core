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

/// <summary>
/// Interactive confirmation handler. Task 71 removed every local yes/no confirmation
/// for Grail actions; the single remaining use is true Windows hibernate
/// (<c>suspend_pc:hibernate</c>) requested locally, which still asks and is never
/// allowed from remote channels.
/// </summary>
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
/// Non-interactive policy gate evaluated before any tool runs (Task 71):
/// kill switch, closed tool registry and autonomy blocks (read-only folders,
/// allowlists, sensitive/away-mode blocks) still apply, but no action asks for
/// a local yes/no confirmation. The only exception is a tool that explicitly
/// declares <see cref="IConditionalConfirmationTool.RequiresConfirmation"/>
/// (today only true Windows hibernate): locally it asks through the handler,
/// from remote channels it is denied outright without prompting.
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
        bool isAwayExecution = false,
        bool isRemoteExecution = false)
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

        // Non-interactive autonomy blocks (read-only folders, away-mode bans)
        // stay in force for every write/destructive tool.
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
        }

        bool requiresConfirmation = resolvedTool is IConditionalConfirmationTool conditionalTool &&
            conditionalTool.RequiresConfirmation(arguments, out _);

        if (!requiresConfirmation)
        {
            return new PolicyEvaluation(
                IsPermitted: true,
                Decision: PolicyDecision.Allowed,
                RiskLevel: riskLevel,
                ReasonCode: "NoConfirmationRequired",
                UserFacingMessage: "OK");
        }

        // Only true Windows hibernate reaches this point. It never runs from a
        // remote channel and never prompts the local user on behalf of one.
        if (isRemoteExecution || isAwayExecution)
        {
            return new PolicyEvaluation(
                IsPermitted: false,
                Decision: PolicyDecision.DeniedByPolicy,
                RiskLevel: riskLevel,
                ReasonCode: "HibernateRemoteForbidden",
                UserFacingMessage: "L'ibernazione Windows vera non può essere avviata da remoto: chiedila direttamente sul PC.");
        }

        if (_confirmationHandler is null)
        {
            return new PolicyEvaluation(
                IsPermitted: false,
                Decision: PolicyDecision.DeniedNoConfirmationHandler,
                RiskLevel: riskLevel,
                ReasonCode: "NoConfirmationHandler",
                UserFacingMessage: "Ibernazione Windows vera bloccata: nessuna conferma locale disponibile in questa sessione.");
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
                UserFacingMessage: $"Ibernazione Windows vera rifiutata dall'utente.");
    }
}
