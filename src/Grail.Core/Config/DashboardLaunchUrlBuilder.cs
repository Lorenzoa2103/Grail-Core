namespace Grail.Core.Config;

/// <summary>
/// Task 63: costruisce l'URL di "Apri dashboard" con i campi già compilati.
/// Nel frammento (#...) viaggiano SOLO dati non segreti: indirizzo backend,
/// indirizzo Tailscale diretto (o nome MagicDNS se il ponte HTTPS non è
/// ancora pronto) e nome PC. Mai chiavi API/dashboard, passphrase o token:
/// il frammento non viene inviato al server e la dashboard lo rimuove dalla
/// barra degli indirizzi appena letto.
/// </summary>
public static class DashboardLaunchUrlBuilder
{
    public const string BackendUrlParam = "grail_backend_url";
    public const string DirectUrlParam = "grail_direct_url";
    public const string TailscaleDnsParam = "grail_tailscale_dns";
    public const string DeviceIdParam = "grail_device_id";

    /// <returns>URL dashboard con frammento di prefill, oppure null se
    /// l'indirizzo dashboard non è un'origine HTTPS valida.</returns>
    public static string? Build(
        string? dashboardUrl,
        string? backendUrl,
        string? directTailscaleUrl,
        string? tailscaleDnsName,
        string? deviceId)
    {
        if (!OnlineEndpointsConfigStore.TryNormalizeHttpsOriginUrl(dashboardUrl, out string dashboard, out _))
        {
            return null;
        }

        var parts = new List<string>();

        if (OnlineEndpointsConfigStore.TryNormalizeHttpsOriginUrl(backendUrl, out string backend, out _))
        {
            parts.Add($"{BackendUrlParam}={Uri.EscapeDataString(backend)}");
        }

        if (TryNormalizeDirectTailscaleUrl(directTailscaleUrl, out string direct))
        {
            parts.Add($"{DirectUrlParam}={Uri.EscapeDataString(direct)}");
        }
        else if (TryNormalizeTailscaleDnsName(tailscaleDnsName, out string dns))
        {
            // Ponte HTTPS non pronto: precompila comunque il nome MagicDNS,
            // la dashboard dichiara il passo mancante e lascia correggere.
            parts.Add($"{TailscaleDnsParam}={Uri.EscapeDataString(dns)}");
        }

        string cleanDevice = (deviceId ?? string.Empty).Trim();
        if (cleanDevice.Length is >= 1 and <= 64 &&
            cleanDevice.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
        {
            parts.Add($"{DeviceIdParam}={Uri.EscapeDataString(cleanDevice)}");
        }

        return parts.Count == 0 ? dashboard : $"{dashboard}/#{string.Join("&", parts)}";
    }

    /// <summary>Normalizza un indirizzo diretto Tailscale: HTTPS *.ts.net,
    /// anche senza schema e senza porta (ponte HTTPS su 443).</summary>
    public static bool TryNormalizeDirectTailscaleUrl(string? raw, out string normalized)
    {
        normalized = string.Empty;
        string trimmed = (raw ?? string.Empty).Trim().TrimEnd('/');
        if (trimmed.Length == 0)
        {
            return false;
        }

        string withScheme = trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                            trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : "https://" + trimmed.TrimStart('/');

        if (!Uri.TryCreate(withScheme, UriKind.Absolute, out Uri? uri) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment) ||
            (uri.AbsolutePath.Length > 0 && uri.AbsolutePath != "/") ||
            !uri.Host.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // La vecchia porta locale HTTP non è raggiungibile da una dashboard
        // HTTPS: il ponte tailscale serve espone lo stesso nome in HTTPS.
        normalized = uri.Port is 80 or 443 or 18470
            ? $"https://{uri.Host.ToLowerInvariant()}"
            : $"https://{uri.Host.ToLowerInvariant()}:{uri.Port}";
        return true;
    }

    public static bool TryNormalizeTailscaleDnsName(string? raw, out string normalized)
    {
        normalized = string.Empty;
        string trimmed = (raw ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();
        if (trimmed.Length == 0 ||
            !trimmed.EndsWith(".ts.net", StringComparison.Ordinal) ||
            trimmed.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '-')))
        {
            return false;
        }

        normalized = trimmed;
        return true;
    }
}
