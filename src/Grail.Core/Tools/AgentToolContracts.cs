using System.Text.Json;

namespace Grail.Core.Tools;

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
/// Optional policy hook for tools where only a strictly explicit, product-approved action
/// may bypass local interactive confirmation (KillSwitch and audit remain mandatory).
/// </summary>
public interface IConditionalConfirmationTool
{
    bool RequiresConfirmation(JsonElement arguments, out string bypassReasonCode);
}

/// <summary>
/// Optional hook for typed tools that create, overwrite, or modify a local file.
/// Allows the agent loop to capture a pre-write snapshot and post-write hash for scoped undo.
/// </summary>
public interface IFileModifyingTool
{
    string? GetTargetFilePath(JsonElement arguments);

    IReadOnlyList<string> GetTargetFilePaths(JsonElement arguments) =>
        GetTargetFilePath(arguments) is { Length: > 0 } single ? [single] : [];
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
