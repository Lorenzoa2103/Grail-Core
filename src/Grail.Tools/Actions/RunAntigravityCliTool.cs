using System.Text.Json;
using Grail.Core.Antigravity;
using Grail.Core.Tools;
using Grail.Tools.System;

namespace Grail.Tools.Actions;

/// <summary>
/// Typed agent tool that invokes Antigravity CLI (agy) strictly inside a configured project workspace allowlist,
/// with mandatory local confirmation (DestructiveOrAdmin), timeout + process-tree kill, global KillSwitch,
/// output redaction/truncation, and metadata-only audit logging.
/// </summary>
public sealed class RunAntigravityCliTool : IAgentTool
{
    private static readonly IReadOnlySet<string> AllowedModes =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ask", "code" };

    private readonly AntigravityCliService _service;

    public ToolDefinition Definition { get; }

    public RunAntigravityCliTool(AntigravityCliService service)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));

        Definition = new ToolDefinition(
            Name: AntigravityCliService.ToolName,
            Description: "Invoca Antigravity CLI (agy) quando l'utente in chat chiede di scrivere, creare, modificare, correggere o analizzare codice. Se 'workspace' è omesso, usa automaticamente il workspace dedicato alla chat (o il primo workspace autorizzato). Usa mode='ask' (modalità plan, solo lettura) per domande/analisi (default) e mode='code' (modalità accept-edits) solo per modifiche esplicite al codice. Parte subito senza conferma (cartelle autorizzate e Stop emergenza restano).",
            RiskLevel: ToolRiskLevel.DestructiveOrAdmin,
            ParametersSchema: ToolArgumentParser.ParseSchema("""
                {
                  "type": "object",
                  "properties": {
                    "prompt": {
                      "type": "string",
                      "description": "Descrizione chiara del compito di codice o della domanda da affidare ad Antigravity CLI (max 4000 caratteri)."
                    },
                    "workspace": {
                      "type": "string",
                      "description": "Percorso assoluto opzionale della cartella di progetto configurata in allowlist. Se omesso, usa automaticamente il workspace dedicato alla chat."
                    },
                    "subdirectory": {
                      "type": "string",
                      "description": "Sottocartella relativa opzionale dentro il workspace consentito (niente '..' o percorsi assoluti)."
                    },
                    "mode": {
                      "type": "string",
                      "enum": ["ask", "code"],
                      "description": "Modalità tipizzata: 'ask' (plan, solo domande/analisi senza modifiche, default) o 'code' (accept-edits, solo per modifiche codice)."
                    },
                    "timeout_seconds": {
                      "type": "integer",
                      "description": "Timeout opzionale in secondi (5..600, limitato dal default configurato)."
                    }
                  },
                  "required": ["prompt"]
                }
                """));
    }

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetRequiredString(
                arguments,
                "prompt",
                AntigravityCliDefaults.MaxPromptLength,
                out string prompt,
                out string? promptErr))
        {
            return new ToolExecutionResult(false, string.Empty, promptErr);
        }

        string workspace = string.Empty;
        if (arguments.ValueKind == JsonValueKind.Object &&
            arguments.TryGetProperty("workspace", out JsonElement wsProp) &&
            wsProp.ValueKind == JsonValueKind.String)
        {
            workspace = wsProp.GetString()?.Trim() ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(workspace))
        {
            workspace = AntigravityCliService.ResolveChatWorkspace(_service.LoadSettings());
        }

        if (string.IsNullOrWhiteSpace(workspace))
        {
            return new ToolExecutionResult(
                false,
                string.Empty,
                "Nessuna cartella workspace autorizzata per AGY CLI. Configurane o creane una nelle Impostazioni guidate (rotella ingranaggio).");
        }

        if (workspace.Length > 512)
        {
            return new ToolExecutionResult(false, string.Empty, "Il percorso workspace supera il limite massimo di 512 caratteri.");
        }

        if (!ToolArgumentParser.TryGetOptionalFilter(
                arguments,
                "subdirectory",
                AntigravityCliDefaults.MaxSubdirectoryLength,
                out string? subdirectory,
                out string? subErr))
        {
            return new ToolExecutionResult(false, string.Empty, subErr);
        }

        if (!ToolArgumentParser.TryGetAllowedString(
                arguments,
                "mode",
                "ask",
                AllowedModes,
                out string modeRaw,
                out string? modeErr))
        {
            return new ToolExecutionResult(false, string.Empty, modeErr);
        }

        int? timeoutSeconds = null;
        if (arguments.ValueKind == JsonValueKind.Object &&
            arguments.TryGetProperty("timeout_seconds", out JsonElement timeoutProp) &&
            timeoutProp.ValueKind != JsonValueKind.Null)
        {
            if (!ToolArgumentParser.TryGetClampedInt(
                    arguments,
                    "timeout_seconds",
                    AntigravityCliDefaults.DefaultTimeoutSeconds,
                    AntigravityCliDefaults.MinTimeoutSeconds,
                    AntigravityCliDefaults.MaxTimeoutSeconds,
                    out int parsedTimeout,
                    out string? timeoutErr))
            {
                return new ToolExecutionResult(false, string.Empty, timeoutErr);
            }

            timeoutSeconds = parsedTimeout;
        }

        AntigravityTaskMode mode = string.Equals(modeRaw, "ask", StringComparison.OrdinalIgnoreCase)
            ? AntigravityTaskMode.Ask
            : AntigravityTaskMode.Code;

        var request = new AntigravityCliRequest(
            Prompt: prompt,
            WorkspacePath: workspace,
            WorkingSubdirectory: subdirectory,
            Mode: mode,
            TimeoutSeconds: timeoutSeconds,
            TriggerSource: "tool");

        AntigravityCliResult result = await _service
            .RunAfterPolicyEvaluationAsync(request, cancellationToken)
            .ConfigureAwait(false);

        string payload = JsonSerializer.Serialize(new
        {
            ok = result.IsSuccess,
            outcome = result.Outcome.ToString(),
            exit_code = result.ExitCode,
            workspace = result.WorkspaceName,
            mode = modeRaw,
            cli_mode = mode == AntigravityTaskMode.Ask ? "plan" : "accept-edits",
            duration_ms = result.DurationMs,
            was_truncated = result.WasTruncated,
            output_length = result.OriginalOutputLength,
            output = result.Output,
            error = result.ErrorMessage
        });

        return new ToolExecutionResult(
            IsSuccess: result.IsSuccess,
            Output: payload,
            ErrorMessage: result.IsSuccess ? null : result.ErrorMessage);
    }
}
