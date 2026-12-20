using System.Globalization;
using System.Text;

namespace Grail.Core.BrowserCopilot;

/// <summary>
/// Abbinamento deterministico tra il nome di campo richiesto dal modello
/// o dall'utente ("First Name") e i segnali reali letti nello snapshot
/// Playwright MCP: nome accessibile, testo vicino al campo, placeholder,
/// id/name/autocomplete/type quando esposti. Non scrive mai a caso: una
/// corrispondenza vale solo se è la migliore in modo univoco.
/// </summary>
public static class BrowserFieldMatcher
{
    private const int MinimumScore = 60;

    // Concetti canonici e sinonimi ragionevoli (italiano/inglese e valori
    // standard di autocomplete HTML). Le chiavi sono già normalizzate.
    private static readonly IReadOnlyDictionary<string, string> AliasToConcept =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["first name"] = "firstname",
            ["firstname"] = "firstname",
            ["given name"] = "firstname",
            ["nome"] = "firstname",
            ["fname"] = "firstname",
            ["last name"] = "lastname",
            ["lastname"] = "lastname",
            ["surname"] = "lastname",
            ["family name"] = "lastname",
            ["cognome"] = "lastname",
            ["lname"] = "lastname",
            ["full name"] = "fullname",
            ["fullname"] = "fullname",
            ["nome e cognome"] = "fullname",
            ["nome completo"] = "fullname",
            ["nominativo"] = "fullname",
            ["name"] = "fullname",
            ["title"] = "title",
            ["titolo"] = "title",
            ["salutation"] = "title",
            ["honorific prefix"] = "title",
            ["middle initial"] = "middleinitial",
            ["middle name"] = "middleinitial",
            ["email"] = "email",
            ["e mail"] = "email",
            ["posta elettronica"] = "email",
            ["phone"] = "phone",
            ["telephone"] = "phone",
            ["telefono"] = "phone",
            ["cellulare"] = "phone",
            ["mobile"] = "phone",
            ["tel"] = "phone",
            ["city"] = "city",
            ["citta"] = "city",
            ["comune"] = "city",
            ["address"] = "address",
            ["indirizzo"] = "address",
            ["street address"] = "address",
            ["address line 1"] = "address",
            ["zip"] = "zip",
            ["zip code"] = "zip",
            ["postal code"] = "zip",
            ["cap"] = "zip",
            ["codice postale"] = "zip",
            ["country"] = "country",
            ["paese"] = "country",
            ["nazione"] = "country",
            ["state"] = "state",
            ["province"] = "state",
            ["provincia"] = "state",
            ["regione"] = "state",
            ["company"] = "company",
            ["azienda"] = "company",
            ["societa"] = "company",
            ["organization"] = "company",
            ["organisation"] = "company",
            ["website"] = "website",
            ["web site"] = "website",
            ["sito"] = "website",
            ["sito web"] = "website",
            ["url"] = "website",
            ["position"] = "role",
            ["job title"] = "role",
            ["role"] = "role",
            ["ruolo"] = "role",
            ["professione"] = "role",
            ["username"] = "username",
            ["user id"] = "username",
            ["userid"] = "username",
            ["nome utente"] = "username",
        };

    /// <summary>
    /// Normalizza un segnale o una richiesta per il confronto: minuscole,
    /// accenti rimossi, camelCase e separatori (underscore, trattini,
    /// punti) trasformati in spazi, punteggiatura finale rimossa.
    /// "firstName", "first_name" e "First Name:" diventano "first name".
    /// </summary>
    public static string NormalizeForMatch(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var spaced = new StringBuilder(text.Length + 8);
        char previous = '\0';
        foreach (char ch in text.Trim())
        {
            if (char.IsUpper(ch) && (char.IsLower(previous) || char.IsDigit(previous)))
            {
                spaced.Append(' ');
            }

            spaced.Append(ch);
            previous = ch;
        }

        string decomposed = spaced.ToString().Normalize(NormalizationForm.FormD);
        var cleaned = new StringBuilder(decomposed.Length);
        foreach (char ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            cleaned.Append(char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : ' ');
        }

        return string.Join(' ', cleaned.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Punteggio 0-100 di un campo rispetto al nome richiesto.</summary>
    public static int ScoreField(BrowserPageField field, string? requestedLabel)
    {
        string requested = NormalizeForMatch(requestedLabel);
        if (requested.Length == 0)
        {
            return 0;
        }

        // Richiesta per riferimento esatto dello snapshot (es. "e37").
        if (string.Equals(field.Ref, requestedLabel?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return 100;
        }

        int best = 0;
        foreach (string hint in field.EffectiveMatchHints)
        {
            best = Math.Max(best, ScoreHint(NormalizeForMatch(hint), requested));
            if (best == 100)
            {
                break;
            }
        }

        return best;
    }

    /// <summary>
    /// Restituisce il campo solo se è la corrispondenza migliore in modo
    /// univoco. In caso di pareggio o di punteggio insufficiente restituisce
    /// null: meglio fermarsi che scrivere nel campo sbagliato.
    /// </summary>
    public static BrowserPageField? FindUniqueMatch(
        IEnumerable<BrowserPageField> fields,
        string? requestedLabel,
        out int bestScore,
        out int matchCount)
    {
        bestScore = 0;
        matchCount = 0;
        BrowserPageField? best = null;

        foreach (BrowserPageField field in fields)
        {
            int score = ScoreField(field, requestedLabel);
            if (score < MinimumScore)
            {
                continue;
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = field;
                matchCount = 1;
            }
            else if (score == bestScore)
            {
                matchCount++;
            }
        }

        return matchCount == 1 ? best : null;
    }

    private static int ScoreHint(string hint, string requested)
    {
        if (hint.Length == 0)
        {
            return 0;
        }

        if (string.Equals(hint, requested, StringComparison.Ordinal))
        {
            return 100;
        }

        string? requestedConcept = ConceptOfExactAlias(requested);
        string? hintConcept = ConceptOfExactAlias(hint);
        if (requestedConcept is not null && string.Equals(requestedConcept, hintConcept, StringComparison.Ordinal))
        {
            return 92;
        }

        // Il segnale contiene un sinonimo del concetto richiesto, per
        // esempio placeholder "Inserisci il nome" per "First Name".
        if (requestedConcept is not null &&
            string.Equals(ConceptContainedIn(hint), requestedConcept, StringComparison.Ordinal))
        {
            return 84;
        }

        if (ContainsPhrase(hint, requested) || ContainsPhrase(requested, hint))
        {
            return 72;
        }

        string[] requestedTokens = requested.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string[] hintTokens = hint.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (requestedTokens.Length > 0 && requestedTokens.All(t => hintTokens.Contains(t, StringComparer.Ordinal)))
        {
            return 68;
        }

        return 0;
    }

    private static string? ConceptOfExactAlias(string normalized) =>
        AliasToConcept.TryGetValue(normalized, out string? concept) ? concept : null;

    private static string? ConceptContainedIn(string normalizedHint)
    {
        string? bestConcept = null;
        int bestAliasLength = 0;
        foreach (KeyValuePair<string, string> alias in AliasToConcept)
        {
            if (alias.Key.Length > bestAliasLength && ContainsPhrase(normalizedHint, alias.Key))
            {
                bestAliasLength = alias.Key.Length;
                bestConcept = alias.Value;
            }
        }

        return bestConcept;
    }

    private static bool ContainsPhrase(string text, string phrase) =>
        phrase.Length > 0 &&
        (" " + text + " ").Contains(" " + phrase + " ", StringComparison.Ordinal);
}
