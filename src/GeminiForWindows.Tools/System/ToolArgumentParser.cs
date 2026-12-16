using System.Text.Json;

namespace GeminiForWindows.Tools.System;

/// <summary>
/// Shared JSON argument parsing and validation helpers for typed Windows tools.
/// </summary>
internal static class ToolArgumentParser
{
    public static JsonElement ParseSchema(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    public static bool TryGetClampedInt(
        JsonElement arguments,
        string name,
        int defaultValue,
        int min,
        int max,
        out int value,
        out string? error)
    {
        value = defaultValue;
        error = null;

        if (arguments.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return true;
        }

        if (arguments.ValueKind != JsonValueKind.Object)
        {
            error = "Gli argomenti devono essere un oggetto JSON.";
            return false;
        }

        if (!arguments.TryGetProperty(name, out JsonElement prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out int raw))
        {
            error = $"Il parametro '{name}' deve essere un intero.";
            return false;
        }

        value = Math.Clamp(raw, min, max);
        return true;
    }

    public static bool TryGetOptionalFilter(
        JsonElement arguments,
        string name,
        int maxLength,
        out string? value,
        out string? error)
    {
        value = null;
        error = null;

        if (arguments.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return true;
        }

        if (arguments.ValueKind != JsonValueKind.Object)
        {
            error = "Gli argomenti devono essere un oggetto JSON.";
            return false;
        }

        if (!arguments.TryGetProperty(name, out JsonElement prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            error = $"Il parametro '{name}' deve essere una stringa.";
            return false;
        }

        string? raw = prop.GetString()?.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            return true;
        }

        if (raw.Length > maxLength)
        {
            error = $"Il parametro '{name}' supera la lunghezza massima ({maxLength}).";
            return false;
        }

        value = raw;
        return true;
    }

    public static bool TryGetAllowedString(
        JsonElement arguments,
        string name,
        string defaultValue,
        IReadOnlySet<string> allowedValues,
        out string value,
        out string? error)
    {
        value = defaultValue;
        error = null;

        if (arguments.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return true;
        }

        if (arguments.ValueKind != JsonValueKind.Object)
        {
            error = "Gli argomenti devono essere un oggetto JSON.";
            return false;
        }

        if (!arguments.TryGetProperty(name, out JsonElement prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            error = $"Il parametro '{name}' deve essere una stringa.";
            return false;
        }

        string raw = (prop.GetString() ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(raw))
        {
            return true;
        }

        if (!allowedValues.Contains(raw))
        {
            error = $"Valore non consentito per '{name}': '{raw}'. Valori ammessi: {string.Join(", ", allowedValues)}.";
            return false;
        }

        value = raw;
        return true;
    }

    public static bool TryGetRequiredString(
        JsonElement arguments,
        string name,
        int maxLength,
        out string value,
        out string? error)
    {
        value = string.Empty;
        error = null;

        if (arguments.ValueKind != JsonValueKind.Object)
        {
            error = "Gli argomenti devono essere un oggetto JSON.";
            return false;
        }

        if (!arguments.TryGetProperty(name, out JsonElement prop) || prop.ValueKind != JsonValueKind.String)
        {
            error = $"Il parametro obbligatorio '{name}' deve essere una stringa.";
            return false;
        }

        string raw = (prop.GetString() ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(raw))
        {
            error = $"Il parametro obbligatorio '{name}' non può essere vuoto.";
            return false;
        }

        if (raw.Length > maxLength)
        {
            error = $"Il parametro '{name}' supera la lunghezza massima ({maxLength}).";
            return false;
        }

        value = raw;
        return true;
    }

    public static bool TryGetRequiredInt(
        JsonElement arguments,
        string name,
        out int value,
        out string? error)
    {
        value = 0;
        error = null;

        if (arguments.ValueKind != JsonValueKind.Object)
        {
            error = "Gli argomenti devono essere un oggetto JSON.";
            return false;
        }

        if (!arguments.TryGetProperty(name, out JsonElement prop) ||
            prop.ValueKind != JsonValueKind.Number ||
            !prop.TryGetInt32(out int parsed))
        {
            error = $"Il parametro obbligatorio '{name}' deve essere un intero.";
            return false;
        }

        value = parsed;
        return true;
    }
}
