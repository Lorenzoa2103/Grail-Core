using System.Text.Json;
using GeminiForWindows.Core.Antigravity;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.Tools.System;

namespace GeminiForWindows.Tools.Actions;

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
            Description: "Avvia Antigravity CLI (agy) per un compito di codice esclusivamente dentro un workspace di progetto in allowlist. Richiede sempre conferma locale tramite policy engine.",
            RiskLevel: ToolRiskLevel.DestructiveOrAdmin,
            ParametersSchema: ToolArgumentParser.ParseSchema("""
                {
                  "type": "object",
                  "properties": {
                    "prompt": {
                      "type": "string",
                      "description": "Descrizione chiara del compito di codice da affidare ad Antigravity CLI (max 4000 caratteri)."
                    },
                    "workspace": {
                      "type": "string",
                      "description": "Percorso assoluto della cartella di progetto configurata in allowlist."
                    },
                    "subdirectory": {
                      "type": "string",
                      "description": "Sottocartella relativa opzionale dentro il workspace consentito (niente '..' o percorsi assoluti)."
                    },
                    "mode": {
                      "type": "string",
                      "enum": ["ask", "code"],
                      "description": "Modalità di esecuzione tipizzata: 'ask' (analisi/domanda) o 'code' (compito di codice, default)."
                    },
                    "timeout_seconds": {
                      "type": "integer",
                      "description": "Timeout opzionale in secondi (5..600, limitato dal default configurato)."
                    }
                  },
                  "required": ["prompt", "workspace"]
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

        if (!ToolArgumentParser.TryGetRequiredString(
                arguments,
                "workspace",
                512,
                out string workspace,
                out string? wsErr))
        {
            return new ToolExecutionResult(false, string.Empty, wsErr);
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
                "code",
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
            .RunAfterPolicyApprovalAsync(request, cancellationToken)
            .ConfigureAwait(false);

        string payload = JsonSerializer.Serialize(new
        {
            ok = result.IsSuccess,
            outcome = result.Outcome.ToString(),
            exit_code = result.ExitCode,
            workspace = result.WorkspaceName,
            mode = modeRaw,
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
