using System.Text.Json;
using Grail.Core.Tools;

namespace Grail.Core.Mcp;

public static class McpClientDefaults
{
    public const string ProtocolVersion = "2025-03-26";
    public const string ConfigFileName = "mcp-client-config.json";
    public const string ToolNamePrefix = "mcp__";
    public const int DefaultTimeoutSeconds = 30;
    public const int MinTimeoutSeconds = 3;
    public const int MaxTimeoutSeconds = 180;
    public const int MaxResponseLineChars = 1_048_576;
    public const int MaxArgumentsCount = 32;
    public const int MaxArgumentLength = 512;
}

public sealed record McpServerConfig(
    string Id,
    string DisplayName,
    string Command,
    List<string>? Arguments = null,
    string? WorkingDirectory = null,
    bool IsEnabled = false,
    bool UserApproved = false,
    ToolRiskLevel DefaultRiskLevel = ToolRiskLevel.ReversibleWrite,
    string? Notes = null)
{
    public List<string> SafeArguments => Arguments ?? [];
}

public sealed record McpClientConfig(
    bool ClientEnabled = false,
    List<string>? AllowedCommands = null,
    List<McpServerConfig>? Servers = null,
    int CallTimeoutSeconds = McpClientDefaults.DefaultTimeoutSeconds)
{
    public static readonly McpClientConfig Default = new(
        ClientEnabled: false,
        AllowedCommands: [],
        Servers: [],
        CallTimeoutSeconds: McpClientDefaults.DefaultTimeoutSeconds);

    public List<string> SafeAllowedCommands => AllowedCommands ?? [];
    public List<McpServerConfig> SafeServers => Servers ?? [];

    public McpClientConfig Normalize() => new(
        ClientEnabled: ClientEnabled,
        AllowedCommands: SafeAllowedCommands
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList(),
        Servers: SafeServers
            .Where(s => s is not null && !string.IsNullOrWhiteSpace(s.Id))
            .GroupBy(s => s.Id.Trim().ToLowerInvariant(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList(),
        CallTimeoutSeconds: Math.Clamp(CallTimeoutSeconds, McpClientDefaults.MinTimeoutSeconds, McpClientDefaults.MaxTimeoutSeconds));
}

public sealed record McpServerPreset(
    string Id,
    string DisplayName,
    string Description,
    string Command,
    IReadOnlyList<string> Arguments,
    ToolRiskLevel RecommendedRiskLevel,
    string SetupNote);

public static class McpPresetCatalog
{
    public static IReadOnlyList<McpServerPreset> All { get; } =
    [
        new(
            Id: "playwright",
            DisplayName: "Playwright MCP (Browser Co-pilota — Estensione)",
            Description: "Server MCP ufficiale Microsoft (@playwright/mcp) in modalità --extension sul tuo browser Chrome o Edge già loggato.",
            Command: "npx",
            Arguments: ["-y", "@playwright/mcp@latest", "--extension"],
            RecommendedRiskLevel: ToolRiskLevel.ReversibleWrite,
            SetupNote: "Richiede Node.js, il pacchetto ufficiale @playwright/mcp e l'estensione Playwright MCP Bridge su Chrome o Edge. Puoi preparare e collegare tutto in modo guidato dalla scheda 16. Browser co-pilota."),
        new(
            Id: "filesystem",
            DisplayName: "Filesystem MCP",
            Description: "Accesso file tramite server MCP ufficiale su una cartella scelta da te.",
            Command: "npx",
            Arguments: ["-y", "@modelcontextprotocol/server-filesystem", "C:\\percorso\\cartella"],
            RecommendedRiskLevel: ToolRiskLevel.ReversibleWrite,
            SetupNote: "Sostituisci l'ultimo argomento con la cartella autorizzata e approva 'npx' nei comandi consentiti. Richiede Node.js."),
        new(
            Id: "memory",
            DisplayName: "Memory MCP",
            Description: "Grafo di memoria locale esposto come server MCP.",
            Command: "npx",
            Arguments: ["-y", "@modelcontextprotocol/server-memory"],
            RecommendedRiskLevel: ToolRiskLevel.ReversibleWrite,
            SetupNote: "Richiede Node.js installato manualmente. Nessuna installazione silenziosa."),
        new(
            Id: "time",
            DisplayName: "Time MCP",
            Description: "Orario e conversioni di fuso orario locali.",
            Command: "uvx",
            Arguments: ["mcp-server-time"],
            RecommendedRiskLevel: ToolRiskLevel.ReadOnly,
            SetupNote: "Richiede Python/uv installato manualmente. Approva 'uvx' nei comandi consentiti prima di connettere.")
    ];
}

public sealed record McpDiscoveredTool(
    string ServerId,
    string RemoteName,
    string RegisteredName,
    string Description,
    ToolRiskLevel RiskLevel,
    bool ReadOnlyHint,
    bool DestructiveHint,
    JsonElement InputSchema);

public sealed record McpServerStatus(
    string ServerId,
    string DisplayName,
    bool IsEnabled,
    bool UserApproved,
    bool IsConnected,
    int ToolCount,
    string StatusLabel,
    string StatusMessage);

public sealed record McpConnectResult(
    bool IsSuccess,
    string ServerId,
    int ToolCount,
    string Message);

public interface IMcpClientTransport : IAsyncDisposable
{
    bool IsConnected { get; }
    Task StartAsync(CancellationToken cancellationToken = default);
    Task SendLineAsync(string jsonLine, CancellationToken cancellationToken = default);
    Task<string?> ReadLineAsync(CancellationToken cancellationToken = default);
}

