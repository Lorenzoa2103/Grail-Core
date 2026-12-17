using System.Text.Json;
using Grail.Core.Tools;

namespace Grail.Core.Agent;

public sealed record SubagentTaskSpec(
    string Title,
    string Instruction,
    int? MaxSteps = null);

/// <summary>
/// Typed orchestration tool that delegates independent sub-tasks to parallel subagents
/// with isolated context, individual step/time caps, and single-subagent stop.
/// Never exposed inside a subagent (no nested subagents).
/// </summary>
public sealed class RunSubagentsTool : IAgentTool
{
    private readonly Func<IReadOnlyList<SubagentTaskSpec>, CancellationToken, Task<ToolExecutionResult>> _executor;

    public ToolDefinition Definition { get; }

    public RunSubagentsTool(Func<IReadOnlyList<SubagentTaskSpec>, CancellationToken, Task<ToolExecutionResult>> executor)
    {
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        Definition = CreateDefinition();
    }

    public static ToolDefinition CreateDefinition()
    {
        using JsonDocument doc = JsonDocument.Parse("""
            {
              "type": "object",
              "required": ["tasks"],
              "properties": {
                "tasks": {
                  "type": "array",
                  "description": "Elenco di sotto-compiti indipendenti da eseguire in parallelo.",
                  "items": {
                    "type": "object",
                    "required": ["title", "instruction"],
                    "properties": {
                      "title": { "type": "string", "description": "Titolo breve della card (max 80 caratteri)." },
                      "instruction": { "type": "string", "description": "Istruzione chiara e autoconclusiva per il subagente." },
                      "max_steps": { "type": "integer", "description": "Limite opzionale di passi per questo subagente." }
                    }
                  }
                }
              }
            }
            """);

        return new ToolDefinition(
            Name: AgentDefaults.RunSubagentsToolName,
            Description: "Delega sotto-compiti indipendenti a subagenti paralleli con contesto proprio e tetti propri.",
            RiskLevel: ToolRiskLevel.ReadOnly,
            ParametersSchema: doc.RootElement.Clone());
    }

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (arguments.ValueKind != JsonValueKind.Object ||
            !arguments.TryGetProperty("tasks", out JsonElement tasksEl) ||
            tasksEl.ValueKind != JsonValueKind.Array)
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, "Specifica l'array 'tasks' con almeno un sotto-compito."));
        }

        var specs = new List<SubagentTaskSpec>();
        foreach (JsonElement item in tasksEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            string title = item.TryGetProperty("title", out JsonElement tEl) && tEl.ValueKind == JsonValueKind.String
                ? (tEl.GetString() ?? string.Empty).Trim()
                : string.Empty;
            string instruction = item.TryGetProperty("instruction", out JsonElement iEl) && iEl.ValueKind == JsonValueKind.String
                ? (iEl.GetString() ?? string.Empty).Trim()
                : string.Empty;
            int? maxSteps = item.TryGetProperty("max_steps", out JsonElement mEl) && mEl.ValueKind == JsonValueKind.Number && mEl.TryGetInt32(out int parsedMax)
                ? parsedMax
                : null;

            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(instruction))
            {
                continue;
            }

            if (title.Length > 80) title = title[..80].TrimEnd() + "…";
            if (instruction.Length > 4000) instruction = instruction[..4000].TrimEnd();

            specs.Add(new SubagentTaskSpec(title, instruction, maxSteps));
        }

        if (specs.Count == 0)
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, "Nessun sotto-compito valido trovato in 'tasks'."));
        }

        if (specs.Count > AgentDefaults.MaxSubagentsPerBatch)
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, $"Troppi subagenti in un solo batch (massimo {AgentDefaults.MaxSubagentsPerBatch})."));
        }

        return _executor(specs, cancellationToken);
    }
}

