using System.Diagnostics;
using System.Text.Json;
using Grail.Core.Tools;
using Grail.Tools.System;

namespace Grail.Tools.Actions;

/// <summary>
/// Launches an application strictly from a closed allowlist without shell execution.
/// </summary>
public sealed class StartAppTool : IAgentTool
{
    public static readonly IReadOnlyDictionary<string, string> DefaultAllowlist =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["notepad"] = "notepad.exe",
            ["calc"] = "calc.exe",
            ["mspaint"] = "mspaint.exe",
            ["explorer"] = "explorer.exe",
            ["taskmgr"] = "taskmgr.exe",
            ["mstsc"] = "mstsc.exe",
            ["snippingtool"] = "snippingtool.exe",
            // Fotocamera Windows: unico protocollo URI consentito, conferma via policy (webcam).
            ["fotocamera"] = "microsoft.windows.camera:",
            ["camera"] = "microsoft.windows.camera:"
        };

    private readonly IReadOnlyDictionary<string, string> _allowlist;
    private readonly Func<ProcessStartInfo, int?> _processStarter;

    public ToolDefinition Definition { get; }

    public StartAppTool(
        IReadOnlyDictionary<string, string>? allowlist = null,
        Func<ProcessStartInfo, int?>? processStarter = null)
    {
        _allowlist = allowlist ?? DefaultAllowlist;
        _processStarter = processStarter ?? StartProcessDefault;

        string allowedList = string.Join(", ", _allowlist.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
        Definition = new ToolDefinition(
            Name: "start_app",
            Description: $"Avvia un'applicazione Windows esclusivamente dalla allowlist consentita ({allowedList}). Richiede conferma tramite policy engine.",
            RiskLevel: ToolRiskLevel.ReversibleWrite,
            ParametersSchema: ToolArgumentParser.ParseSchema("""
                {
                  "type": "object",
                  "properties": {
                    "app_name": {
                      "type": "string",
                      "description": "Nome breve dell'app in allowlist (es. notepad, calc, mspaint, explorer, taskmgr, mstsc, snippingtool, fotocamera, camera)."
                    }
                  },
                  "required": ["app_name"]
                }
                """));
    }

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetRequiredString(arguments, "app_name", 64, out string appName, out string? err))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, err));
        }

        if (!_allowlist.TryGetValue(appName, out string? executable) || string.IsNullOrWhiteSpace(executable))
        {
            string allowed = string.Join(", ", _allowlist.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
            return Task.FromResult(new ToolExecutionResult(
                false,
                string.Empty,
                $"Applicazione '{appName}' non presente nella allowlist. App consentite: {allowed}."));
        }

        bool isAllowlistedCameraProtocol = string.Equals(
            executable, "microsoft.windows.camera:", StringComparison.Ordinal);
        if (!isAllowlistedCameraProtocol &&
            (executable.Contains("://", StringComparison.Ordinal) ||
             executable.EndsWith(":", StringComparison.Ordinal)))
        {
            return Task.FromResult(new ToolExecutionResult(
                false,
                string.Empty,
                "Protocollo URI non presente nella allowlist."));
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            // ShellExecute solo per il protocollo ufficiale Fotocamera; mai per eseguibili.
            UseShellExecute = isAllowlistedCameraProtocol
        };

        try
        {
            int? pid = _processStarter(startInfo);
            string json = JsonSerializer.Serialize(new
            {
                app_name = appName.ToLowerInvariant(),
                executable,
                started = true,
                pid
            });
            return Task.FromResult(new ToolExecutionResult(true, json));
        }
        catch (Exception ex)
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, $"Impossibile avviare '{appName}': {ex.Message}"));
        }
    }

    private static int? StartProcessDefault(ProcessStartInfo startInfo)
    {
        using Process? proc = Process.Start(startInfo);
        return proc?.Id;
    }
}
