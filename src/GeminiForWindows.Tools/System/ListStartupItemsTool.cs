using System.Text.Json;
using GeminiForWindows.Core.Tools;
using Microsoft.Win32;

namespace GeminiForWindows.Tools.System;

/// <summary>
/// Read-only tool listing Windows startup entries from Registry Run keys and Startup folders.
/// </summary>
public sealed class ListStartupItemsTool : IAgentTool
{
    public const int DefaultLimit = 30;
    public const int MaxLimit = 100;

    private static readonly (string Label, RegistryHive Hive, RegistryView View, string SubKey)[] RunKeySources =
    [
        ("HKCU\\Run", RegistryHive.CurrentUser, RegistryView.Default, @"Software\Microsoft\Windows\CurrentVersion\Run"),
        ("HKLM\\Run", RegistryHive.LocalMachine, RegistryView.Registry64, @"Software\Microsoft\Windows\CurrentVersion\Run"),
        ("HKLM\\WOW6432Node\\Run", RegistryHive.LocalMachine, RegistryView.Registry32, @"Software\Microsoft\Windows\CurrentVersion\Run")
    ];

    public ToolDefinition Definition { get; } = new(
        Name: "list_startup_items",
        Description: "Elenca i programmi configurati all'avvio di Windows (chiavi Registry Run e cartelle Startup) in sola lettura.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "name_filter": { "type": "string", "description": "Filtro opzionale sul nome della voce di avvio." },
                "limit": { "type": "integer", "description": "Numero massimo di voci restituite (1-100, default 30)." }
              }
            }
            """));

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetOptionalFilter(arguments, "name_filter", 64, out string? nameFilter, out string? filterErr))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, filterErr));
        }

        if (!ToolArgumentParser.TryGetClampedInt(arguments, "limit", DefaultLimit, 1, MaxLimit, out int limit, out string? limitErr))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, limitErr));
        }

        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, "Strumento disponibile solo su Windows."));
        }

        var items = new List<(string Name, string Source, string Command)>();

        foreach ((string label, RegistryHive hive, RegistryView view, string subKeyPath) in RunKeySources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
                using RegistryKey? runKey = baseKey.OpenSubKey(subKeyPath);
                if (runKey is null)
                {
                    continue;
                }

                foreach (string valueName in runKey.GetValueNames())
                {
                    if (string.IsNullOrWhiteSpace(valueName))
                    {
                        continue;
                    }

                    if (nameFilter is not null && !valueName.Contains(nameFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string cmd = (runKey.GetValue(valueName)?.ToString() ?? string.Empty).Trim();
                    if (cmd.Length > 160)
                    {
                        cmd = string.Concat(cmd.AsSpan(0, 160), "...");
                    }

                    items.Add((valueName, label, cmd));
                }
            }
            catch
            {
                // Skip inaccessible registry keys.
            }
        }

        CollectStartupFolder("UserStartupFolder", Environment.GetFolderPath(Environment.SpecialFolder.Startup), nameFilter, items);
        CollectStartupFolder("CommonStartupFolder", Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), nameFilter, items);

        var selected = items
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Source, StringComparer.Ordinal)
            .Take(limit)
            .Select(i => new
            {
                name = i.Name,
                source = i.Source,
                command = i.Command
            })
            .ToArray();

        string json = JsonSerializer.Serialize(new
        {
            total_matched = items.Count,
            returned = selected.Length,
            startup_items = selected
        });

        return Task.FromResult(new ToolExecutionResult(true, json));
    }

    private static void CollectStartupFolder(
        string sourceLabel,
        string folderPath,
        string? nameFilter,
        List<(string Name, string Source, string Command)> items)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            return;
        }

        try
        {
            foreach (string file in Directory.EnumerateFiles(folderPath))
            {
                string fileName = Path.GetFileName(file);
                if (string.Equals(fileName, "desktop.ini", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (nameFilter is not null && !fileName.Contains(nameFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                items.Add((fileName, sourceLabel, fileName));
            }
        }
        catch
        {
            // Skip inaccessible startup directories.
        }
    }
}
