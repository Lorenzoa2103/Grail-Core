using System.Text.Json;
using Grail.Core.Chat;
using Grail.Core.Tools;

namespace Grail.Core.Agent;

/// <summary>
/// Progressive tool discovery: keeps the initial context lightweight by exposing a core subset
/// plus category-matched tools and a typed <see cref="DiscoverToolsTool"/> when the registry grows
/// beyond <see cref="AgentSettings.ProgressiveDiscoveryThreshold"/>.
/// Strictly confined to the closed <see cref="ToolRegistry"/> (no shell, no dynamic/unregistered tools).
/// </summary>
public static class AgentToolDiscovery
{
    public static readonly HashSet<string> CoreToolNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "get_system_status",
        "get_pc_status",
        "list_processes",
        "list_services",
        "list_directory",
        "search_files",
        "get_file_info",
        "run_antigravity_cli",
        AgentDefaults.DiscoverToolsName,
        AgentDefaults.RunSubagentsToolName,
        "load_skill"
    };

    private static readonly Dictionary<string, ChatToolCategory> CategoryAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["system"] = ChatToolCategory.SystemStatus,
        ["system_status"] = ChatToolCategory.SystemStatus,
        ["sistema"] = ChatToolCategory.SystemStatus,
        ["processes"] = ChatToolCategory.ProcessesAndServices,
        ["services"] = ChatToolCategory.ProcessesAndServices,
        ["processes_and_services"] = ChatToolCategory.ProcessesAndServices,
        ["processi"] = ChatToolCategory.ProcessesAndServices,
        ["servizi"] = ChatToolCategory.ProcessesAndServices,
        ["apps"] = ChatToolCategory.AppsAndStartup,
        ["startup"] = ChatToolCategory.AppsAndStartup,
        ["apps_and_startup"] = ChatToolCategory.AppsAndStartup,
        ["app"] = ChatToolCategory.AppsAndStartup,
        ["files"] = ChatToolCategory.Files,
        ["file"] = ChatToolCategory.Files,
        ["cartelle"] = ChatToolCategory.Files,
        ["power"] = ChatToolCategory.Power,
        ["alimentazione"] = ChatToolCategory.Power,
        ["code"] = ChatToolCategory.CodeAndAgy,
        ["agy"] = ChatToolCategory.CodeAndAgy,
        ["code_and_agy"] = ChatToolCategory.CodeAndAgy,
        ["codice"] = ChatToolCategory.CodeAndAgy,
        ["snapshot"] = ChatToolCategory.Snapshot,
        ["report"] = ChatToolCategory.Snapshot,
        ["settings"] = ChatToolCategory.Settings,
        ["impostazioni"] = ChatToolCategory.Settings,
        ["ui"] = ChatToolCategory.UiAutomation,
        ["ui_automation"] = ChatToolCategory.UiAutomation,
        ["interfaccia"] = ChatToolCategory.UiAutomation,
        ["web"] = ChatToolCategory.Web,
        ["browser"] = ChatToolCategory.Web,
        ["internet"] = ChatToolCategory.Web,
        ["maintenance"] = ChatToolCategory.Maintenance,
        ["manutenzione"] = ChatToolCategory.Maintenance,
        ["disk"] = ChatToolCategory.Maintenance,
        ["disco"] = ChatToolCategory.Maintenance,
        ["health"] = ChatToolCategory.Maintenance,
        ["salute"] = ChatToolCategory.Maintenance,
        ["mcp"] = ChatToolCategory.Mcp,
        ["esterni"] = ChatToolCategory.Mcp,
        ["playwright"] = ChatToolCategory.Mcp,
        ["media"] = ChatToolCategory.Media,
        ["musica"] = ChatToolCategory.Media,
        ["audio"] = ChatToolCategory.Media,
        ["volume"] = ChatToolCategory.Media,
        ["automation"] = ChatToolCategory.Automation,
        ["automazioni"] = ChatToolCategory.Automation,
        ["automazione"] = ChatToolCategory.Automation,
        ["workflow"] = ChatToolCategory.Automation,
        ["flusso"] = ChatToolCategory.Automation,
        ["n8n"] = ChatToolCategory.Automation,
        ["zapier"] = ChatToolCategory.Automation,
        ["webhook"] = ChatToolCategory.Automation,
        ["worker"] = ChatToolCategory.Automation
    };

    public static bool ShouldUseProgressiveDiscovery(
        IReadOnlyList<ToolDefinition>? availableTools,
        AgentSettings settings,
        bool emergencyQuotaMode) =>
        settings.ProgressiveToolDiscoveryEnabled
        && !emergencyQuotaMode
        && availableTools is not null
        && availableTools.Count > settings.ProgressiveDiscoveryThreshold;

    public static List<ToolDefinition> SelectInitialTools(
        IReadOnlyList<ToolDefinition> availableTools,
        ChatIntentClassification classification,
        bool readOnlyOnly,
        ToolDefinition discoverToolDefinition)
    {
        var selected = new List<ToolDefinition>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (ToolDefinition tool in availableTools)
        {
            if (readOnlyOnly && tool.RiskLevel != ToolRiskLevel.ReadOnly)
            {
                continue;
            }

            bool isCore = CoreToolNames.Contains(tool.Name);
            ChatToolCategory cat = ChatIntentRouter.GetToolCategory(tool.Name);
            bool matchesIntent = cat != ChatToolCategory.None && (classification.Categories & cat) != 0;

            if ((isCore || matchesIntent) && seen.Add(tool.Name))
            {
                selected.Add(ChatIntentRouter.CompactTool(tool));
            }
        }

        if (seen.Add(discoverToolDefinition.Name))
        {
            selected.Add(discoverToolDefinition);
        }

        return selected;
    }

    public static string CategoryKey(ChatToolCategory category) =>
        category switch
        {
            ChatToolCategory.SystemStatus => "system_status",
            ChatToolCategory.ProcessesAndServices => "processes_and_services",
            ChatToolCategory.AppsAndStartup => "apps_and_startup",
            ChatToolCategory.Files => "files",
            ChatToolCategory.Power => "power",
            ChatToolCategory.CodeAndAgy => "code_and_agy",
            ChatToolCategory.Snapshot => "snapshot",
            ChatToolCategory.Settings => "settings",
            ChatToolCategory.UiAutomation => "ui_automation",
            ChatToolCategory.Web => "web",
            ChatToolCategory.Maintenance => "maintenance",
            ChatToolCategory.Mcp => "mcp",
            ChatToolCategory.Media => "media",
            ChatToolCategory.Automation => "automation",
            _ => "other"
        };

    public static bool TryParseCategory(string? raw, out ChatToolCategory category, out bool isAll)
    {
        isAll = false;
        category = ChatToolCategory.None;
        if (string.IsNullOrWhiteSpace(raw))
        {
            isAll = true;
            return true;
        }

        string trimmed = raw.Trim().ToLowerInvariant();
        if (trimmed is "all" or "tutte" or "tutti" or "*")
        {
            isAll = true;
            return true;
        }

        return CategoryAliases.TryGetValue(trimmed, out category);
    }

    public static IReadOnlyList<string> SupportedCategoryKeys { get; } =
    [
        "all",
        "system_status",
        "processes_and_services",
        "apps_and_startup",
        "files",
        "power",
        "code_and_agy",
        "snapshot",
        "settings",
        "ui_automation",
        "web",
        "maintenance",
        "mcp",
        "media",
        "automation"
    ];
}

/// <summary>
/// Read-only scoped tool that discovers additional typed tools from the closed <see cref="ToolRegistry"/>
/// and notifies the active agent run so they become callable on the next loop round.
/// </summary>
public sealed class DiscoverToolsTool : IAgentTool
{
    private readonly IReadOnlyList<ToolDefinition> _catalog;
    private readonly bool _readOnlyOnly;
    private readonly Action<IReadOnlyList<ToolDefinition>>? _onDiscovered;

    public ToolDefinition Definition { get; }

    public DiscoverToolsTool(
        IReadOnlyList<ToolDefinition> catalog,
        bool readOnlyOnly = false,
        Action<IReadOnlyList<ToolDefinition>>? onDiscovered = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _readOnlyOnly = readOnlyOnly;
        _onDiscovered = onDiscovered;

        string enumValues = string.Join(", ", AgentToolDiscovery.SupportedCategoryKeys.Select(k => $"\"{k}\""));
        using JsonDocument doc = JsonDocument.Parse($$"""
            {
              "type": "object",
              "properties": {
                "category": { "type": "string", "enum": [{{enumValues}}], "description": "Categoria di strumenti da cercare." },
                "query": { "type": "string", "description": "Parola chiave opzionale (max 80 caratteri)." }
              }
            }
            """);

        Definition = new ToolDefinition(
            Name: AgentDefaults.DiscoverToolsName,
            Description: "Cerca altri strumenti tipizzati nel registro per categoria o parola chiave e li rende disponibili nel passo successivo.",
            RiskLevel: ToolRiskLevel.ReadOnly,
            ParametersSchema: doc.RootElement.Clone());
    }

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string? categoryRaw = null;
        string? query = null;
        if (arguments.ValueKind == JsonValueKind.Object)
        {
            if (arguments.TryGetProperty("category", out JsonElement catEl) && catEl.ValueKind == JsonValueKind.String)
            {
                categoryRaw = catEl.GetString();
            }

            if (arguments.TryGetProperty("query", out JsonElement qEl) && qEl.ValueKind == JsonValueKind.String)
            {
                query = qEl.GetString()?.Trim();
                if (query is { Length: > 80 })
                {
                    query = query[..80];
                }
            }
        }

        if (!AgentToolDiscovery.TryParseCategory(categoryRaw, out ChatToolCategory targetCat, out bool isAll))
        {
            return Task.FromResult(new ToolExecutionResult(
                false,
                string.Empty,
                $"Categoria non valida. Valori ammessi: {string.Join(", ", AgentToolDiscovery.SupportedCategoryKeys)}."));
        }

        var matched = new List<ToolDefinition>();
        foreach (ToolDefinition tool in _catalog)
        {
            if (string.Equals(tool.Name, AgentDefaults.DiscoverToolsName, StringComparison.Ordinal))
            {
                continue;
            }

            if (_readOnlyOnly && tool.RiskLevel != ToolRiskLevel.ReadOnly)
            {
                continue;
            }

            ChatToolCategory toolCat = ChatIntentRouter.GetToolCategory(tool.Name);
            if (!isAll && toolCat != targetCat)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(query) &&
                !tool.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !tool.Description.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            matched.Add(tool);
        }

        if (matched.Count > 0)
        {
            _onDiscovered?.Invoke(matched);
        }

        var payload = new
        {
            category = isAll ? "all" : AgentToolDiscovery.CategoryKey(targetCat),
            read_only_only = _readOnlyOnly,
            discovered_count = matched.Count,
            tools = matched.Select(t => new
            {
                name = t.Name,
                category = AgentToolDiscovery.CategoryKey(ChatIntentRouter.GetToolCategory(t.Name)),
                risk_level = t.RiskLevel.ToString(),
                description = ChatIntentRouter.CompactTool(t).Description
            }).ToArray()
        };

        return Task.FromResult(new ToolExecutionResult(true, JsonSerializer.Serialize(payload)));
    }
}
