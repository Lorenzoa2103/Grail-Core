using System.Text.Json;

namespace GeminiForWindows.Core.Tools;

public enum ToolRiskLevel
{
    ReadOnly,
    ReversibleWrite,
    DestructiveOrAdmin
}

public sealed record ToolDefinition(
    string Name,
    string Description,
    ToolRiskLevel RiskLevel,
    JsonElement ParametersSchema);

public sealed record ToolExecutionResult(
    bool IsSuccess,
    string Output,
    string? ErrorMessage = null);

public interface IAgentTool
{
    ToolDefinition Definition { get; }
    Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default);
}

/// <summary>
/// Closed allowlist of typed tools available to the model.
/// </summary>
public sealed class ToolRegistry
{
    private readonly Dictionary<string, IAgentTool> _tools;

    public IReadOnlyList<ToolDefinition> Definitions { get; }

    public ToolRegistry(IEnumerable<IAgentTool> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);

        _tools = new Dictionary<string, IAgentTool>(StringComparer.Ordinal);
        var definitions = new List<ToolDefinition>();

        foreach (IAgentTool tool in tools)
        {
            ArgumentNullException.ThrowIfNull(tool);
            string name = tool.Definition.Name;
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("Ogni strumento deve avere un nome valido.", nameof(tools));
            }

            if (!_tools.TryAdd(name, tool))
            {
                throw new ArgumentException($"Strumento duplicato nel registry: '{name}'.", nameof(tools));
            }

            definitions.Add(tool.Definition);
        }

        Definitions = definitions;
    }

    public bool TryGetTool(string name, out IAgentTool? tool) =>
        _tools.TryGetValue(name, out tool);
}
