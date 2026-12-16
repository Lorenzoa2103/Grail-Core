using System.Text.Json;
using GeminiForWindows.Core.Settings;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.Tools.System;

namespace GeminiForWindows.Tools.Settings;

/// <summary>
/// Read-only: lists the closed set of reversible settings with current value, allowed values and recent undoable changes.
/// </summary>
public sealed class ListWindowsSettingsTool(ReversibleSettingsService service) : IAgentTool
{
    private readonly ReversibleSettingsService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: "list_windows_settings",
        Description: "Elenca le impostazioni Windows reversibili consentite (lista chiusa, solo utente corrente), con valore attuale, valori ammessi e ultime modifiche annullabili.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: ToolArgumentParser.ParseSchema("""{"type":"object","properties":{}}"""));

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        var settings = _service.GetCurrentStates().Select(s => new
        {
            setting = s.Definition.Id,
            name = s.Definition.DisplayName,
            current = s.EffectiveLabel,
            allowed = s.Definition.Options.Select(o => o.Label).ToArray()
        });

        var changes = _service.GetRecentChanges(10).Select(c => new
        {
            change_id = c.ChangeId,
            setting = c.SettingId,
            status = c.Status.ToString(),
            created_utc = c.CreatedUtc
        });

        return Task.FromResult(new ToolExecutionResult(true, JsonSerializer.Serialize(new { settings, recent_changes = changes })));
    }
}

/// <summary>
/// ReversibleWrite: sets one closed-list setting to one of its allowed values. Confirmation comes from PolicyEngine.
/// </summary>
public sealed class SetWindowsSettingTool(ReversibleSettingsService service) : IAgentTool
{
    private readonly ReversibleSettingsService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: ReversibleSettingsService.SetToolName,
        Description: "Modifica un'impostazione Windows reversibile della lista chiusa (salva il valore precedente, annullabile con undo_windows_setting; richiede conferma locale).",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: BuildSchema());

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetRequiredString(arguments, "setting", 64, out string setting, out string? err) ||
            !ToolArgumentParser.TryGetRequiredString(arguments, "value", 32, out string value, out err))
        {
            return new ToolExecutionResult(false, string.Empty, err);
        }

        SettingsOperationResult result = await _service
            .ApplyAfterPolicyApprovalAsync(setting, value, "agent_tool", cancellationToken)
            .ConfigureAwait(false);
        return ToToolResult(result);
    }

    internal static ToolExecutionResult ToToolResult(SettingsOperationResult result)
    {
        string json = JsonSerializer.Serialize(new
        {
            outcome = result.Outcome.ToString(),
            setting = result.SettingId,
            change_id = result.ChangeId,
            message = result.Message
        });
        return new ToolExecutionResult(result.IsSuccess, json, result.IsSuccess ? null : result.Message);
    }

    private static JsonElement BuildSchema()
    {
        string settings = string.Join(", ", ReversibleSettingsCatalog.All.Select(d => $"\"{d.Id}\""));
        string values = string.Join(", ", ReversibleSettingsCatalog.All
            .SelectMany(d => d.Options.Select(o => o.Label))
            .Distinct(StringComparer.Ordinal)
            .Select(l => $"\"{l}\""));
        string allowedHelp = string.Join("; ", ReversibleSettingsCatalog.All
            .Select(d => $"{d.Id}: {string.Join("/", d.Options.Select(o => o.Label))}"));

        return ToolArgumentParser.ParseSchema($$"""
            {
              "type": "object",
              "properties": {
                "setting": { "type": "string", "enum": [{{settings}}], "description": "Impostazione della lista chiusa." },
                "value": { "type": "string", "enum": [{{values}}], "description": "Valore ammesso per l'impostazione ({{allowedHelp}})." }
              },
              "required": ["setting", "value"]
            }
            """);
    }
}

/// <summary>
/// ReversibleWrite: explicit undo of a previous change (latest undoable when change_id is omitted).
/// </summary>
public sealed class UndoWindowsSettingTool(ReversibleSettingsService service) : IAgentTool
{
    private readonly ReversibleSettingsService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: ReversibleSettingsService.UndoToolName,
        Description: "Annulla una modifica di impostazione Windows ripristinando il valore precedente salvato (ultima modifica se change_id è omesso; richiede conferma locale).",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "change_id": { "type": "string", "description": "Identificativo della modifica da annullare (da list_windows_settings). Opzionale." }
              }
            }
            """));

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetOptionalFilter(arguments, "change_id", 64, out string? changeId, out string? err))
        {
            return new ToolExecutionResult(false, string.Empty, err);
        }

        SettingsOperationResult result = await _service
            .UndoAfterPolicyApprovalAsync(changeId, "agent_tool", cancellationToken)
            .ConfigureAwait(false);
        return SetWindowsSettingTool.ToToolResult(result);
    }
}

