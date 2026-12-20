using System.Text;
using System.Text.RegularExpressions;
using Grail.Core.Memory;

namespace Grail.Core.BrowserCopilot;

/// <summary>
/// Builds a transparent, field-by-field form-filling preview plan from a parsed Playwright MCP
/// accessibility snapshot using ONLY explicitly provided values or non-secret facts from local Memory.
/// Never proposes passwords, payment cards, IBANs, OTP codes, or secrets, and never writes before approval.
/// </summary>
public static partial class BrowserMemoryFieldMapper
{
    public static BrowserFormFillPlan BuildPlan(
        BrowserPageSnapshot snapshot,
        IReadOnlyList<MemoryFact>? memoryFacts = null,
        IReadOnlyDictionary<string, string>? userProvidedValues = null,
        IEnumerable<string?>? extraSecrets = null,
        DateTimeOffset? createdUtc = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        Dictionary<string, string> knownMemoryProfile = ExtractSafeProfileFromMemory(memoryFacts, extraSecrets);
        var proposals = new List<BrowserFormFieldProposal>(snapshot.Fields.Count);

        // Assegnazione globale dei valori espliciti: ogni chiave richiesta
        // va a un solo campo, scelto con punteggio univoco su tutti i
        // segnali (nome accessibile, contesto, placeholder, attributi).
        // Se la corrispondenza è ambigua, nessun campo viene assegnato.
        var userAssignments = new Dictionary<string, (string RequestedKey, string Value)>(StringComparer.OrdinalIgnoreCase);
        if (userProvidedValues is { Count: > 0 })
        {
            var usedRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> kvp in userProvidedValues)
            {
                if (string.IsNullOrWhiteSpace(kvp.Key) || string.IsNullOrWhiteSpace(kvp.Value))
                {
                    continue;
                }

                BrowserPageField? match = BrowserFieldMatcher.FindUniqueMatch(
                    snapshot.Fields.Where(f => !f.IsSensitive && !usedRefs.Contains(f.Ref)),
                    kvp.Key.Trim(),
                    kvp.Value.Trim(),
                    out _,
                    out _);
                if (match is not null)
                {
                    usedRefs.Add(match.Ref);
                    userAssignments[match.Ref] = (kvp.Key.Trim(), kvp.Value);
                }
            }
        }

        foreach (BrowserPageField field in snapshot.Fields)
        {
            if (field.IsSensitive)
            {
                proposals.Add(new BrowserFormFieldProposal(
                    FieldRef: field.Ref,
                    FieldLabel: field.Label,
                    FieldType: field.Role,
                    ProposedValue: null,
                    SourceLabel: "Bloccato per privacy",
                    IsBlockedSensitive: true,
                    BlockedReason: field.SensitiveReason ?? "campo sensibile (password/carta/codice)",
                    IsApproved: false));
                continue;
            }

            if (userAssignments.TryGetValue(field.Ref, out (string RequestedKey, string Value) assignment))
            {
                string userVal = assignment.Value;
                if (MemorySecretGuard.ContainsSecret(userVal, extraSecrets) ||
                    BrowserCopilotGuards.IsSensitiveField(string.Join(' ', field.EffectiveMatchHints), field.Role, userVal, out _))
                {
                    proposals.Add(new BrowserFormFieldProposal(
                        FieldRef: field.Ref,
                        FieldLabel: DisplayLabel(field, assignment.RequestedKey),
                        FieldType: field.Role,
                        ProposedValue: null,
                        SourceLabel: "Bloccato per privacy",
                        IsBlockedSensitive: true,
                        BlockedReason: "il valore sembra una password, carta o segreto",
                        IsApproved: false,
                        MatchHints: field.EffectiveMatchHints,
                        RequestedLabel: assignment.RequestedKey));
                    continue;
                }

                proposals.Add(new BrowserFormFieldProposal(
                    FieldRef: field.Ref,
                    FieldLabel: DisplayLabel(field, assignment.RequestedKey),
                    FieldType: field.Role,
                    ProposedValue: userVal.Trim(),
                    SourceLabel: "Valore indicato da te",
                    IsBlockedSensitive: false,
                    BlockedReason: null,
                    IsApproved: true,
                    MatchHints: field.EffectiveMatchHints,
                    RequestedLabel: assignment.RequestedKey));
                continue;
            }

            if (TryMatchMemoryField(string.Join(' ', field.EffectiveMatchHints), knownMemoryProfile, out string memVal))
            {
                proposals.Add(new BrowserFormFieldProposal(
                    FieldRef: field.Ref,
                    FieldLabel: field.Label,
                    FieldType: field.Role,
                    ProposedValue: memVal,
                    SourceLabel: "Memoria locale di Grail",
                    IsBlockedSensitive: false,
                    BlockedReason: null,
                    IsApproved: true,
                    MatchHints: field.EffectiveMatchHints));
                continue;
            }

            proposals.Add(new BrowserFormFieldProposal(
                FieldRef: field.Ref,
                FieldLabel: field.Label,
                FieldType: field.Role,
                ProposedValue: null,
                SourceLabel: "Non trovato in memoria (da inserire tu)",
                IsBlockedSensitive: false,
                BlockedReason: null,
                IsApproved: false));
        }

        IReadOnlyList<BrowserPageButton> submitButtons = snapshot.Buttons
            .Where(b => b.IsHighRiskAction)
            .ToList();

        string planId = $"bfp-{Guid.NewGuid().ToString("N")[..10]}";
        string markdown = FormatPreviewMarkdown(snapshot, proposals, submitButtons);

        return new BrowserFormFillPlan(
            PlanId: planId,
            CreatedUtc: createdUtc ?? DateTimeOffset.UtcNow,
            PageTitle: snapshot.PageTitle,
            PageUrl: snapshot.PageUrl,
            Proposals: proposals,
            HasCaptcha: snapshot.HasCaptcha,
            CaptchaReason: snapshot.CaptchaReason,
            HasBlockedSensitiveFields: proposals.Any(p => p.IsBlockedSensitive),
            SubmitButtons: submitButtons,
            PreviewMarkdown: markdown);
    }

    public static Dictionary<string, string> ExtractSafeProfileFromMemory(
        IReadOnlyList<MemoryFact>? memoryFacts,
        IEnumerable<string?>? extraSecrets = null)
    {
        var profile = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (memoryFacts is null || memoryFacts.Count == 0)
        {
            return profile;
        }

        foreach (MemoryFact fact in memoryFacts)
        {
            if (string.IsNullOrWhiteSpace(fact.Content))
            {
                continue;
            }

            string text = fact.Content.Trim();
            if (MemorySecretGuard.ContainsSecret(text, extraSecrets) ||
                BrowserCopilotGuards.IsSensitiveField(text, null, text, out _))
            {
                continue;
            }

            TryExtractKeyValue(text, EmailRegex(), "email", profile);
            TryExtractKeyValue(text, PhoneRegex(), "phone", profile);
            TryExtractKeyValue(text, FullNameRegex(), "fullname", profile);
            TryExtractKeyValue(text, FirstNameRegex(), "firstname", profile);
            TryExtractKeyValue(text, LastNameRegex(), "lastname", profile);
            TryExtractKeyValue(text, CityRegex(), "city", profile);
            TryExtractKeyValue(text, AddressRegex(), "address", profile);
            TryExtractKeyValue(text, PostalCodeRegex(), "zip", profile);
            TryExtractKeyValue(text, CountryRegex(), "country", profile);
            TryExtractKeyValue(text, CompanyRegex(), "company", profile);
            TryExtractKeyValue(text, WebsiteRegex(), "website", profile);
            TryExtractKeyValue(text, RoleRegex(), "role", profile);

            // Split full name into first/last name when available.
            if (profile.TryGetValue("fullname", out string? full) && !string.IsNullOrWhiteSpace(full))
            {
                string[] parts = full.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2)
                {
                    profile.TryAdd("firstname", parts[0]);
                    profile.TryAdd("lastname", string.Join(' ', parts.Skip(1)));
                }
            }
        }

        return profile;
    }

    private static void TryExtractKeyValue(string text, Regex regex, string key, Dictionary<string, string> target)
    {
        if (target.ContainsKey(key))
        {
            return;
        }

        Match m = regex.Match(text);
        if (!m.Success)
        {
            return;
        }

        string val = m.Groups["val"].Value.Trim().Trim('.', ',', ';', '"', '\'');
        if (string.IsNullOrWhiteSpace(val) || val.Length > 140)
        {
            return;
        }

        if (MemorySecretGuard.ContainsSecret(val))
        {
            return;
        }

        target[key] = val;
    }

    private static string DisplayLabel(BrowserPageField field, string requestedKey) =>
        field.Label.StartsWith(field.Role + " (", StringComparison.OrdinalIgnoreCase)
            ? requestedKey
            : field.Label;

    private static bool TryMatchMemoryField(string label, Dictionary<string, string> profile, out string value)
    {
        value = string.Empty;
        if (profile.Count == 0 || string.IsNullOrWhiteSpace(label))
        {
            return false;
        }

        string l = label.Trim().ToLowerInvariant();
        if ((l.Contains("email") || l.Contains("e-mail") || l.Contains("posta elettronica")) && profile.TryGetValue("email", out string? email))
        {
            value = email;
            return true;
        }

        if ((l.Contains("telefono") || l.Contains("cellulare") || l.Contains("phone") || l.Contains("mobile")) && profile.TryGetValue("phone", out string? phone))
        {
            value = phone;
            return true;
        }

        if ((l.Contains("nome e cognome") || l.Contains("full name") || l == "nominativo") && profile.TryGetValue("fullname", out string? full))
        {
            value = full;
            return true;
        }

        if ((l.Contains("cognome") || l.Contains("last name") || l.Contains("surname")) && profile.TryGetValue("lastname", out string? last))
        {
            value = last;
            return true;
        }

        if ((l.Contains("nome") || l.Contains("first name") || l == "name") && !l.Contains("azienda") && !l.Contains("company") && !l.Contains("utente") && !l.Contains("username"))
        {
            if (profile.TryGetValue("firstname", out string? first))
            {
                value = first;
                return true;
            }

            if (profile.TryGetValue("fullname", out string? fullFallback))
            {
                value = fullFallback;
                return true;
            }
        }

        if ((l.Contains("città") || l.Contains("citta") || l.Contains("city") || l.Contains("comune")) && profile.TryGetValue("city", out string? city))
        {
            value = city;
            return true;
        }

        if ((l.Contains("indirizzo") || l.Contains("via ") || l.Contains("address") || l.Contains("street")) && profile.TryGetValue("address", out string? addr))
        {
            value = addr;
            return true;
        }

        if ((l.Contains("cap") || l.Contains("codice postale") || l.Contains("zip") || l.Contains("postal")) && profile.TryGetValue("zip", out string? zip))
        {
            value = zip;
            return true;
        }

        if ((l.Contains("paese") || l.Contains("nazione") || l.Contains("country")) && profile.TryGetValue("country", out string? country))
        {
            value = country;
            return true;
        }

        if ((l.Contains("azienda") || l.Contains("società") || l.Contains("company") || l.Contains("organization")) && profile.TryGetValue("company", out string? company))
        {
            value = company;
            return true;
        }

        if ((l.Contains("sito") || l.Contains("website") || l.Contains("portfolio") || l.Contains("url")) && profile.TryGetValue("website", out string? site))
        {
            value = site;
            return true;
        }

        if ((l.Contains("ruolo") || l.Contains("professione") || l.Contains("job title") || l.Contains("role")) && profile.TryGetValue("role", out string? role))
        {
            value = role;
            return true;
        }

        return false;
    }

    private static string FormatPreviewMarkdown(
        BrowserPageSnapshot snapshot,
        IReadOnlyList<BrowserFormFieldProposal> proposals,
        IReadOnlyList<BrowserPageButton> submitButtons)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"### Piano di compilazione — {snapshot.PageTitle}");
        if (!string.IsNullOrWhiteSpace(snapshot.PageUrl))
        {
            sb.AppendLine($"Pagina concessa: `{snapshot.PageUrl}`");
        }

        sb.AppendLine();
        sb.AppendLine("**Anteprima campo per campo (nessun dato è stato ancora scritto):**");

        if (proposals.Count == 0)
        {
            sb.AppendLine("- Nessun campo di modulo rilevato nella pagina attuale.");
        }
        else
        {
            foreach (BrowserFormFieldProposal p in proposals)
            {
                if (p.IsBlockedSensitive)
                {
                    sb.AppendLine($"- **{p.FieldLabel}** (`{p.FieldRef}`): **BLOCCATO (pausa privacy)** — {p.BlockedReason}. Grail non compila mai password, carte o codici.");
                }
                else if (!string.IsNullOrWhiteSpace(p.ProposedValue))
                {
                    sb.AppendLine($"- **{p.FieldLabel}** (`{p.FieldRef}`): `{p.ProposedValue}` *(fonte: {p.SourceLabel})*");
                }
                else
                {
                    sb.AppendLine($"- **{p.FieldLabel}** (`{p.FieldRef}`): *(vuoto — {p.SourceLabel})*");
                }
            }
        }

        if (snapshot.HasCaptcha)
        {
            sb.AppendLine();
            sb.AppendLine($"> **Avviso CAPTCHA:** {snapshot.CaptchaReason}. Grail non aggira mai i CAPTCHA: completalo tu nel browser.");
        }

        if (submitButtons.Count > 0)
        {
            sb.AppendLine();
            string labels = string.Join(", ", submitButtons.Select(b => $"\"{b.Label}\""));
            sb.AppendLine($"**Pulsanti finali rilevati ({labels}):** Grail non preme invia, paga o elimina durante la compilazione: lo fa solo se glielo chiedi, e allora subito senza conferma.");
        }

        int readyCount = proposals.Count(p => !p.IsBlockedSensitive && !string.IsNullOrWhiteSpace(p.ProposedValue));
        sb.AppendLine();
        sb.AppendLine(readyCount > 0
            ? $"Compilazione automatica di **{readyCount} campi** sicuri, senza conferma."
            : "Nessun campo pronto da compilare automaticamente. Indicami i valori che vuoi inserire (mai password/carte) oppure completa i campi dalla scheda **16. Browser co-pilota**.");

        return sb.ToString().Trim();
    }

    [GeneratedRegex(@"(?:email|e-mail|posta)\s*(?::|=|è|e')\s*(?<val>[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"(?:telefono|cellulare|phone|tel)\s*(?::|=|è|e')\s*(?<val>\+?[0-9][0-9\s\-]{6,18})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PhoneRegex();

    [GeneratedRegex(@"(?:mi\s+chiamo|nome\s+completo|nome\s+e\s+cognome|full\s+name)\s*(?::|=|è|e')?\s*(?<val>[A-ZÀ-Ý][a-zà-ÿ']+(?:\s+[A-ZÀ-Ý][a-zà-ÿ']+){1,2})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FullNameRegex();

    [GeneratedRegex(@"(?:^|[,;\s])(?:nome|first\s+name)\s*(?::|=|è|e')\s*(?<val>[A-Za-zÀ-ÿ'\-]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FirstNameRegex();

    [GeneratedRegex(@"(?:cognome|last\s+name|surname)\s*(?::|=|è|e')\s*(?<val>[A-Za-zÀ-ÿ'\-\s]{2,40}?)(?=$|[,;\n])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LastNameRegex();

    [GeneratedRegex(@"(?:citt[àa]|abito\s+a|vivo\s+a|city)\s*(?::|=|è|e')?\s*(?<val>[A-Za-zÀ-ÿ'\-\s]{2,40}?)(?=$|[,;\n])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CityRegex();

    [GeneratedRegex(@"(?:indirizzo|address)\s*(?::|=|è|e')\s*(?<val>[^;\n]{4,100})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AddressRegex();

    [GeneratedRegex(@"(?:cap|codice\s+postale|zip)\s*(?::|=|è|e')\s*(?<val>[0-9]{4,10})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PostalCodeRegex();

    [GeneratedRegex(@"(?:paese|nazione|country)\s*(?::|=|è|e')\s*(?<val>[A-Za-zÀ-ÿ'\-\s]{2,40}?)(?=$|[,;\n])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CountryRegex();

    [GeneratedRegex(@"(?:azienda|lavoro\s+(?:in|per|da)|company)\s*(?::|=|è|e')?\s*(?<val>[^,;\n]{2,60})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CompanyRegex();

    [GeneratedRegex(@"(?:sito|website|portfolio)\s*(?::|=|è|e')\s*(?<val>https?://[^\s,;]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WebsiteRegex();

    [GeneratedRegex(@"(?:ruolo|professione|job\s+title)\s*(?::|=|è|e')\s*(?<val>[^,;\n]{2,60})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RoleRegex();
}

