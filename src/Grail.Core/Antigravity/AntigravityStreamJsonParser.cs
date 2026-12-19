using System.Text.Json;

namespace Grail.Core.Antigravity;

public sealed record AntigravityParsedEvent(
    string Type,
    string? ConversationId,
    string Text,
    bool IsError);

/// <summary>
/// Parser tollerante degli eventi NDJSON di `agy -p --output-format stream-json`
/// (envelope con type init/step_update/result e conversation_id, verifica fattibilità
/// 2026-12-19). Campi cercati anche annidati perché la forma esatta degli step può
/// variare tra versioni CLI: un evento sconosciuto resta un evento, mai un crash.
/// Righe non JSON diventano eventi "output" con il testo grezzo (poi redatto a monte).
/// </summary>
public static class AntigravityStreamJsonParser
{
    private static readonly string[] ConversationIdKeys =
        ["conversation_id", "conversationId", "session_id", "sessionId"];

    private static readonly string[] TextKeys =
        ["result", "response", "text", "delta", "content", "message", "output"];

    public static AntigravityParsedEvent ParseLine(string line)
    {
        string trimmed = (line ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return new AntigravityParsedEvent("empty", null, string.Empty, false);
        }

        JsonDocument? doc = null;
        try
        {
            doc = JsonDocument.Parse(trimmed);
        }
        catch (JsonException)
        {
            return new AntigravityParsedEvent("output", null, trimmed, false);
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new AntigravityParsedEvent("output", null, trimmed, false);
            }

            string type = FirstString(root, "type", "event", "kind") ?? "event";
            string? conversationId = FindString(root, ConversationIdKeys, depth: 3);
            bool isError =
                type.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                (root.TryGetProperty("is_error", out JsonElement isErrorEl) &&
                 isErrorEl.ValueKind == JsonValueKind.True) ||
                root.TryGetProperty("error", out JsonElement errorEl) &&
                errorEl.ValueKind is JsonValueKind.String or JsonValueKind.Object;

            string text = string.Empty;
            if (isError)
            {
                text = FindString(root, ["error", "message", "result", "text"], depth: 3) ?? string.Empty;
            }

            if (text.Length == 0)
            {
                text = FindString(root, TextKeys, depth: 3) ?? string.Empty;
            }

            return new AntigravityParsedEvent(type, conversationId, text, isError);
        }
    }

    /// <summary>Classifica onesta degli errori noti di agy dal testo dichiarato dalla CLI.</summary>
    public static AntigravityBridgeErrorKind ClassifyErrorText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return AntigravityBridgeErrorKind.None;
        }

        string lower = text.ToLowerInvariant();
        if (ContainsAny(lower,
                "quota", "rate limit", "rate_limit", "429", "resource_exhausted",
                "resource exhausted", "usage limit", "limit exceeded", "too many requests"))
        {
            return AntigravityBridgeErrorKind.QuotaExhausted;
        }

        if (ContainsAny(lower,
                "not authenticated", "not logged in", "login required", "sign in",
                "unauthorized", "401", "credentials", "authentication required",
                "please log in", "auth required"))
        {
            return AntigravityBridgeErrorKind.NotAuthenticated;
        }

        return AntigravityBridgeErrorKind.None;
    }

    private static bool ContainsAny(string haystack, params string[] needles) =>
        needles.Any(n => haystack.Contains(n, StringComparison.Ordinal));

    private static string? FirstString(JsonElement obj, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (obj.TryGetProperty(key, out JsonElement el) &&
                el.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(el.GetString()))
            {
                return el.GetString()!.Trim();
            }
        }

        return null;
    }

    private static string? FindString(JsonElement element, string[] keys, int depth)
    {
        if (depth < 0)
        {
            return null;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            string? direct = FirstString(element, keys);
            if (direct is not null)
            {
                return direct;
            }

            foreach (JsonProperty prop in element.EnumerateObject())
            {
                string? nested = FindString(prop.Value, keys, depth - 1);
                if (nested is not null)
                {
                    return nested;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                string? nested = FindString(item, keys, depth - 1);
                if (nested is not null)
                {
                    return nested;
                }
            }
        }

        return null;
    }
}
