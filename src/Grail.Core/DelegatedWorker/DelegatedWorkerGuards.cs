using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Grail.Core.Tools;
using Grail.Core.Web;

namespace Grail.Core.DelegatedWorker;

/// <summary>
/// Strict validation guards, HMAC-SHA256 webhook signing, and ready-to-import Italian examples
/// for the Delegated Worker (n8n local + Zapier cloud).
/// </summary>
public static partial class DelegatedWorkerGuards
{
    public static bool TryValidateN8nWebhookPath(string? rawPath, out string normalizedPath, out string? errorMessage)
    {
        normalizedPath = string.Empty;
        errorMessage = null;

        string trimmed = (rawPath ?? string.Empty).Trim().Trim('/');
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            errorMessage = "Inserisci il percorso del webhook n8n (es. grail-nota).";
            return false;
        }

        if (trimmed.Length > 120 || trimmed.Any(char.IsControl))
        {
            errorMessage = "Percorso webhook n8n non valido o troppo lungo.";
            return false;
        }

        if (trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.Contains('?', StringComparison.Ordinal) ||
            trimmed.Contains('#', StringComparison.Ordinal) ||
            trimmed.Contains('\\', StringComparison.Ordinal) ||
            trimmed.Contains('@', StringComparison.Ordinal))
        {
            errorMessage = "Il percorso webhook n8n non può contenere '..', '?', '#', '\\' o '@'.";
            return false;
        }

        if (!SafeWebhookPathRegex().IsMatch(trimmed))
        {
            errorMessage = "Usa solo lettere, numeri, trattini '-', underscore '_' e '/'.";
            return false;
        }

        normalizedPath = trimmed;
        return true;
    }

    public static bool TryBuildN8nWebhookUri(int port, string webhookPath, out Uri? uri, out string? errorMessage)
    {
        uri = null;
        if (port is < DelegatedWorkerDefaults.MinPort or > DelegatedWorkerDefaults.MaxPort)
        {
            errorMessage = $"La porta locale n8n deve essere compresa tra {DelegatedWorkerDefaults.MinPort} e {DelegatedWorkerDefaults.MaxPort}.";
            return false;
        }

        if (!TryValidateN8nWebhookPath(webhookPath, out string cleanPath, out errorMessage))
        {
            return false;
        }

        string url = $"http://{DelegatedWorkerDefaults.DefaultN8nHost}:{port}/webhook/{cleanPath}";
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed) || !IsStrictLoopbackHost(parsed.IdnHost))
        {
            errorMessage = "L'endpoint n8n locale deve restare rigorosamente su 127.0.0.1.";
            return false;
        }

        uri = parsed;
        errorMessage = null;
        return true;
    }

    public static bool TryBuildN8nHealthUri(int port, out Uri? uri)
    {
        uri = null;
        if (port is < DelegatedWorkerDefaults.MinPort or > DelegatedWorkerDefaults.MaxPort)
        {
            return false;
        }

        return Uri.TryCreate($"http://{DelegatedWorkerDefaults.DefaultN8nHost}:{port}/healthz", UriKind.Absolute, out uri);
    }

    public static bool TryValidateZapierWebhookUrl(string? rawUrl, out Uri? uri, out string? errorMessage)
    {
        uri = null;
        errorMessage = null;

        string trimmed = (rawUrl ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed.Length > 512 || trimmed.Any(char.IsControl))
        {
            errorMessage = "Inserisci un URL Catch Hook Zapier valido (https://hooks.zapier.com/hooks/catch/...).";
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? parsed))
        {
            errorMessage = "URL Zapier non valido.";
            return false;
        }

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "Per Zapier è consentito solo HTTPS (https://hooks.zapier.com/...).";
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.UserInfo))
        {
            errorMessage = "L'URL Zapier non può contenere credenziali nel formato utente:password.";
            return false;
        }

        string host = parsed.IdnHost.Trim().Trim('[', ']').ToLowerInvariant();
        if (WebUrlValidator.IsPrivateOrLocalHost(host) ||
            !string.Equals(host, DelegatedWorkerDefaults.OfficialZapierWebhookHost, StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "Per sicurezza sono consentiti solo webhook ufficiali su hooks.zapier.com.";
            return false;
        }

        if (!parsed.IsDefaultPort)
        {
            errorMessage = "L'URL Zapier deve usare la porta HTTPS predefinita (443).";
            return false;
        }

        if (!parsed.AbsolutePath.StartsWith("/hooks/catch/", StringComparison.OrdinalIgnoreCase) ||
            parsed.AbsolutePath.Length <= "/hooks/catch/".Length + 3)
        {
            errorMessage = "L'URL deve essere un Catch Hook Zapier completo (https://hooks.zapier.com/hooks/catch/<id>/<token>/).";
            return false;
        }

        uri = parsed;
        return true;
    }

    public static bool IsStrictLoopbackHost(string host)
    {
        string clean = (host ?? string.Empty).Trim().Trim('[', ']').ToLowerInvariant();
        if (clean is "localhost" or "127.0.0.1" or "::1")
        {
            return true;
        }

        return IPAddress.TryParse(clean, out IPAddress? ip) && IPAddress.IsLoopback(ip);
    }

    public static string ComputeHmacSha256Signature(string secret, string timestampUnix, string payloadJson)
    {
        byte[] keyBytes = Encoding.UTF8.GetBytes(secret);
        byte[] messageBytes = Encoding.UTF8.GetBytes($"{timestampUnix}.{payloadJson}");
        try
        {
            byte[] hash = HMACSHA256.HashData(keyBytes, messageBytes);
            return "sha256=" + Convert.ToHexStringLower(hash);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyBytes);
        }
    }

    public static string HashIdentifier(string value)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(value.Trim().ToLowerInvariant()));
        return Convert.ToHexStringLower(hash)[..24];
    }

    public static string SlugifyWorkflowId(string name, string? fallbackPrefix = "flusso")
    {
        string lower = (name ?? string.Empty).Trim().ToLowerInvariant();
        var sb = new StringBuilder(lower.Length);
        bool lastDash = false;
        foreach (char c in lower)
        {
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
            {
                sb.Append(c);
                lastDash = false;
            }
            else if (!lastDash && sb.Length > 0)
            {
                sb.Append('-');
                lastDash = true;
            }

            if (sb.Length >= 40)
            {
                break;
            }
        }

        string slug = sb.ToString().Trim('-');
        return string.IsNullOrWhiteSpace(slug)
            ? $"{fallbackPrefix}-{Guid.NewGuid():N}"[..20]
            : slug;
    }

    public static bool ContainsAnyKnownSecret(string text, IEnumerable<string?> secrets)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (string? secret in secrets)
        {
            if (!string.IsNullOrWhiteSpace(secret) && secret.Length >= 8 &&
                text.Contains(secret, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static IReadOnlyList<DelegatedWorkflowExample> GetGuidedExamples() =>
    [
        new(
            Id: "esempio-briefing-mattino",
            Name: "Briefing del mattino",
            Description: "Ogni mattina prepara impegni, email importanti e promemoria e te li recapita dove vuoi.",
            DefaultN8nWebhookPath: "grail-briefing-mattino",
            RiskLevel: ToolRiskLevel.ReversibleWrite,
            SamplePromptIt: "Prepara il briefing del mattino con l'operaio delegato.",
            ZapierStepsIt: "In Zapier: Trigger = Catch Hook, Azione = Gmail / Telegram con il testo del briefing."),
        new(
            Id: "esempio-email-importante",
            Name: "Email importante",
            Description: "Avvisami quando Grail trova una email importante da una persona scelta.",
            DefaultN8nWebhookPath: "grail-email-importante",
            RiskLevel: ToolRiskLevel.ReversibleWrite,
            SamplePromptIt: "Avvisami con il flusso Email importante se arriva posta da quella persona.",
            ZapierStepsIt: "In Zapier: Trigger = Catch Hook, Azione = Telegram / email di avviso."),
        new(
            Id: "esempio-calendario-domani",
            Name: "Calendario di domani",
            Description: "La sera prima riassumi gli impegni di domani dal calendario collegato.",
            DefaultN8nWebhookPath: "grail-calendario-domani",
            RiskLevel: ToolRiskLevel.ReversibleWrite,
            SamplePromptIt: "Riassumi gli impegni di domani con il flusso Calendario di domani.",
            ZapierStepsIt: "In Zapier: Trigger = Catch Hook, Azione = Gmail / Telegram con il riepilogo."),
        new(
            Id: "esempio-backup-finito",
            Name: "Backup finito",
            Description: "Avvisami quando il backup GitHub cifrato è completato.",
            DefaultN8nWebhookPath: "grail-backup-finito",
            RiskLevel: ToolRiskLevel.ReversibleWrite,
            SamplePromptIt: "Usa il flusso Backup finito per avvisarmi a backup completato.",
            ZapierStepsIt: "In Zapier: Trigger = Catch Hook, Azione = Telegram / email."),
        new(
            Id: "esempio-report-settimanale",
            Name: "Report settimanale",
            Description: "Una volta a settimana prepara un riepilogo del PC e dei report.",
            DefaultN8nWebhookPath: "grail-report-settimanale",
            RiskLevel: ToolRiskLevel.ReversibleWrite,
            SamplePromptIt: "Prepara il report settimanale con l'operaio delegato.",
            ZapierStepsIt: "In Zapier: Trigger = Catch Hook, Azione = Google Sheets / email."),
        new(
            Id: "esempio-salva-nota",
            Name: "Salva nota o riepilogo",
            Description: "Invia un titolo e un testo breve da Grail per salvarlo su Notion, Google Sheets o in un file.",
            DefaultN8nWebhookPath: "grail-salva-nota",
            RiskLevel: ToolRiskLevel.ReversibleWrite,
            SamplePromptIt: "Salva questa nota con l'operaio delegato: ricordami la call di domani alle 10.",
            ZapierStepsIt: "In Zapier crea uno Zap: Trigger = Webhooks by Zapier → Catch Hook. Copia l'URL https://hooks.zapier.com/hooks/catch/... qui sotto. Azione = Google Sheets / Notion / Email."),
        new(
            Id: "esempio-invia-notifica",
            Name: "Invia notifica o promemoria",
            Description: "Manda un avviso rapido su Telegram, Discord o email quando Grail completa un controllo o un promemoria.",
            DefaultN8nWebhookPath: "grail-invia-notifica",
            RiskLevel: ToolRiskLevel.ReversibleWrite,
            SamplePromptIt: "Usa il flusso Invia notifica per avvisarmi che il backup è finito.",
            ZapierStepsIt: "In Zapier scegli Trigger = Webhooks by Zapier → Catch Hook e Azione = Gmail / Slack / Telegram."),
        new(
            Id: "esempio-archivia-riepilogo",
            Name: "Smista e archivia email o allegati",
            Description: "Attiva una catena che smista o archivia un elemento esterno (azione sensibile, eseguita senza conferma).",
            DefaultN8nWebhookPath: "grail-archivia-elemento",
            RiskLevel: ToolRiskLevel.DestructiveOrAdmin,
            SamplePromptIt: "Avvia il flusso di archiviazione per il riepilogo della settimana.",
            ZapierStepsIt: "In Zapier scegli Trigger = Catch Hook e Azione = Gmail (etichetta/archivia) o Google Drive. Essendo sensibile resta nel registro; nessuna conferma locale.")
    ];

    /// <summary>
    /// Generates a genuine, standard n8n workflow JSON (importable directly into n8n via "Import from File / URL / Paste")
    /// using official <c>n8n-nodes-base.webhook</c> (Header Auth with <c>X-Grail-Webhook-Secret</c>) and
    /// <c>n8n-nodes-base.respondToWebhook</c>. Never embeds the actual secret value.
    /// </summary>
    public static string BuildImportableN8nWorkflowJson(string workflowName, string webhookPath)
    {
        string safeName = string.IsNullOrWhiteSpace(workflowName) ? "Grail Workflow" : workflowName.Trim();
        string cleanPath = TryValidateN8nWebhookPath(webhookPath, out string p, out _) ? p : "grail-flusso";

        var model = new
        {
            name = $"Grail — {safeName}",
            nodes = new object[]
            {
                new
                {
                    parameters = new Dictionary<string, object?>
                    {
                        ["httpMethod"] = "POST",
                        ["path"] = cleanPath,
                        ["authentication"] = "headerAuth",
                        ["responseMode"] = "responseNode",
                        ["options"] = new Dictionary<string, object?>()
                    },
                    id = "grail-webhook-trigger",
                    name = "Webhook Grail",
                    type = "n8n-nodes-base.webhook",
                    typeVersion = 2,
                    position = new[] { 240, 300 },
                    notes = $"Configura credenziale Header Auth con nome '{DelegatedWorkerDefaults.WebhookSecretHeaderName}' e valore copiato da Grail (Impostazioni → 17. Operaio delegato)."
                },
                new
                {
                    parameters = new Dictionary<string, object?>
                    {
                        ["respondWith"] = "json",
                        ["responseBody"] = "={\"ok\": true, \"workflow\": $json.workflow_name || \"ok\", \"received_at\": $now.toISO()}",
                        ["options"] = new Dictionary<string, object?> { ["responseCode"] = 200 }
                    },
                    id = "grail-respond-node",
                    name = "Rispondi a Grail",
                    type = "n8n-nodes-base.respondToWebhook",
                    typeVersion = 1.1,
                    position = new[] { 560, 300 }
                }
            },
            connections = new Dictionary<string, object>
            {
                ["Webhook Grail"] = new
                {
                    main = new object[]
                    {
                        new object[]
                        {
                            new { node = "Rispondi a Grail", type = "main", index = 0 }
                        }
                    }
                }
            },
            active = false,
            settings = new { executionOrder = "v1" },
            meta = new { templateCredsSetupCompleted = false }
        };

        return JsonSerializer.Serialize(model, new JsonSerializerOptions { WriteIndented = true });
    }

    [GeneratedRegex(@"^[a-zA-Z0-9][a-zA-Z0-9/_-]{0,119}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeWebhookPathRegex();
}

public sealed record DelegatedWorkflowExample(
    string Id,
    string Name,
    string Description,
    string DefaultN8nWebhookPath,
    ToolRiskLevel RiskLevel,
    string SamplePromptIt,
    string ZapierStepsIt);
