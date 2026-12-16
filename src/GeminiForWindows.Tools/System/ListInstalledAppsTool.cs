using System.Text.Json;
using GeminiForWindows.Core.Tools;
using Microsoft.Win32;

namespace GeminiForWindows.Tools.System;

/// <summary>
/// Read-only tool enumerating installed Windows applications from Uninstall registry keys.
/// </summary>
public sealed class ListInstalledAppsTool : IAgentTool
{
    public const int DefaultLimit = 30;
    public const int MaxLimit = 100;

    private static readonly (RegistryHive Hive, RegistryView View, string SubKey)[] UninstallSources =
    [
        (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        (RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        (RegistryHive.CurrentUser, RegistryView.Default, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
    ];

    public ToolDefinition Definition { get; } = new(
        Name: "list_installed_apps",
        Description: "Elenca le applicazioni installate su Windows in sola lettura (dal registro Uninstall) con filtro opzionale sul nome.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "name_filter": { "type": "string", "description": "Filtro opzionale sul nome dell'applicazione." },
                "limit": { "type": "integer", "description": "Numero massimo di app restituite (1-100, default 30)." }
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

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var apps = new List<(string Name, string Version, string Publisher)>();

        foreach ((RegistryHive hive, RegistryView view, string subKeyPath) in UninstallSources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
                using RegistryKey? uninstallKey = baseKey.OpenSubKey(subKeyPath);
                if (uninstallKey is null)
                {
                    continue;
                }

                foreach (string subKeyName in uninstallKey.GetSubKeyNames())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        using RegistryKey? appKey = uninstallKey.OpenSubKey(subKeyName);
                        string? displayName = (appKey?.GetValue("DisplayName") as string)?.Trim();
                        if (string.IsNullOrWhiteSpace(displayName))
                        {
                            continue;
                        }

                        if (nameFilter is not null && !displayName.Contains(nameFilter, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        string version = (appKey?.GetValue("DisplayVersion") as string)?.Trim() ?? string.Empty;
                        string publisher = (appKey?.GetValue("Publisher") as string)?.Trim() ?? string.Empty;
                        string dedupeKey = $"{displayName}|{version}";
                        if (seen.Add(dedupeKey))
                        {
                            apps.Add((displayName, version, publisher));
                        }
                    }
                    catch
                    {
                        // Skip unreadable subkeys.
                    }
                }
            }
            catch
            {
                // Skip inaccessible hives.
            }
        }

        var selected = apps
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(a => new
            {
                name = a.Name,
                version = a.Version,
                publisher = a.Publisher
            })
            .ToArray();

        string json = JsonSerializer.Serialize(new
        {
            total_matched = apps.Count,
            returned = selected.Length,
            apps = selected
        });

        return Task.FromResult(new ToolExecutionResult(true, json));
    }
}
