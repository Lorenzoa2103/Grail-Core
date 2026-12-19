using System.Text.Json;
using Grail.Core.Tools;

namespace Grail.Core.Skills;

/// <summary>
/// Read-only on-demand tool allowing the agent loop to load instructions of an active,
/// user-reviewed local skill. Never loads disabled, modified, or external skills.
/// </summary>
public sealed class LoadSkillTool : IAgentTool
{
    private readonly SkillService _skillService;

    public ToolDefinition Definition { get; }

    public LoadSkillTool(SkillService skillService)
    {
        _skillService = skillService ?? throw new ArgumentNullException(nameof(skillService));

        using JsonDocument doc = JsonDocument.Parse("""
            {
              "type": "object",
              "required": ["name"],
              "properties": {
                "name": { "type": "string", "description": "Identificativo (slug) della skill attiva da caricare." }
              }
            }
            """);

        Definition = new ToolDefinition(
            Name: SkillDefaults.LoadSkillToolName,
            Description: "Carica su richiesta le istruzioni di una skill locale già attivata dall'utente.",
            RiskLevel: ToolRiskLevel.ReadOnly,
            ParametersSchema: doc.RootElement.Clone());
    }

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string? slug = null;
        if (arguments.ValueKind == JsonValueKind.Object &&
            arguments.TryGetProperty("name", out JsonElement nameEl) &&
            nameEl.ValueKind == JsonValueKind.String)
        {
            slug = nameEl.GetString();
        }

        if (string.IsNullOrWhiteSpace(slug))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, "Specifica il parametro 'name' con lo slug della skill."));
        }

        SkillLoadResult loaded = _skillService.LoadEnabledSkillForAgent(slug);
        if (!loaded.IsSuccess)
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, loaded.ErrorMessage ?? "Skill non disponibile."));
        }

        string payload = JsonSerializer.Serialize(new
        {
            slug = loaded.Slug,
            name = loaded.Name,
            notice = "Skill locale attivata dall'utente. Rispetta sempre policy, blocchi sensibili e kill switch di Grail; nessuna conferma sì/no.",
            instructions = loaded.Instructions
        });

        return Task.FromResult(new ToolExecutionResult(true, payload));
    }
}

