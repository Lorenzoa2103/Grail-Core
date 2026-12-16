using System.Diagnostics;
using System.Text.Json;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.Tools.System;

namespace GeminiForWindows.Tools.Actions;

/// <summary>
/// Terminates a single user process by PID with mandatory policy confirmation and critical-process guards.
/// </summary>
public sealed class KillProcessTool : IAgentTool
{
    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "system",
        "idle",
        "registry",
        "memory compression",
        "smss",
        "csrss",
        "wininit",
        "winlogon",
        "services",
        "lsass",
        "svchost",
        "dwm",
        "explorer"
    };

    private readonly Func<int, string?> _processNameResolver;
    private readonly Action<int> _processTerminator;

    public ToolDefinition Definition { get; } = new(
        Name: "kill_process",
        Description: "Termina un processo Windows tramite PID (richiede sempre conferma esplicita; blocca processi critici di sistema e l'app stessa).",
        RiskLevel: ToolRiskLevel.DestructiveOrAdmin,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "pid": { "type": "integer", "description": "PID numerico del processo da terminare (> 4)." }
              },
              "required": ["pid"]
            }
            """));

    public KillProcessTool(
        Func<int, string?>? processNameResolver = null,
        Action<int>? processTerminator = null)
    {
        _processNameResolver = processNameResolver ?? ResolveProcessNameDefault;
        _processTerminator = processTerminator ?? TerminateProcessDefault;
    }

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetRequiredInt(arguments, "pid", out int pid, out string? err))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, err));
        }

        if (pid <= 4)
        {
            return Task.FromResult(new ToolExecutionResult(
                false,
                string.Empty,
                "PID non consentito: i processi di sistema (PID <= 4) sono protetti."));
        }

        if (pid == Environment.ProcessId)
        {
            return Task.FromResult(new ToolExecutionResult(
                false,
                string.Empty,
                "Non è consentito terminare il processo di GeminiForWindows stesso."));
        }

        string? processName;
        try
        {
            processName = _processNameResolver(pid);
        }
        catch (ArgumentException)
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, $"Nessun processo attivo trovato con PID {pid}."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, $"Impossibile ispezionare il processo {pid}: {ex.Message}"));
        }

        if (string.IsNullOrWhiteSpace(processName))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, $"Nessun processo attivo trovato con PID {pid}."));
        }

        if (ProtectedProcessNames.Contains(processName))
        {
            return Task.FromResult(new ToolExecutionResult(
                false,
                string.Empty,
                $"Processo '{processName}' (PID {pid}) protetto: non può essere terminato dall'agente."));
        }

        try
        {
            _processTerminator(pid);
            string json = JsonSerializer.Serialize(new
            {
                pid,
                process_name = processName,
                terminated = true
            });
            return Task.FromResult(new ToolExecutionResult(true, json));
        }
        catch (Exception ex)
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, $"Impossibile terminare il processo '{processName}' (PID {pid}): {ex.Message}"));
        }
    }

    private static string? ResolveProcessNameDefault(int pid)
    {
        using Process proc = Process.GetProcessById(pid);
        return proc.ProcessName;
    }

    private static void TerminateProcessDefault(int pid)
    {
        using Process proc = Process.GetProcessById(pid);
        proc.Kill(entireProcessTree: false);
    }
}
