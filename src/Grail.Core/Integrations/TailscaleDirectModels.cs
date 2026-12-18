using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Grail.Core.Integrations;

public enum ActiveRemoteRoute
{
    None,
    TailscaleDirect,
    RenderCloudFallback
}

public sealed record TailscaleDirectSettings(
    [property: JsonPropertyName("enabled")] bool Enabled = false,
    [property: JsonPropertyName("port")] int Port = 18470,
    [property: JsonPropertyName("prefer_direct_when_available")] bool PreferDirectWhenAvailable = true,
    [property: JsonPropertyName("allow_loopback_for_serve")] bool AllowLoopbackForServe = true)
{
    public const int DefaultPort = 18470;
    public const int MinPort = 1024;
    public const int MaxPort = 65535;

    public static TailscaleDirectSettings Default { get; } = new();
}

/// <summary>
/// Safe status snapshot for the local Tailscale-only direct listener.
/// BoundIpv4 is intended strictly for local PC UI and MUST NEVER be sent to remote Render telemetry.
/// </summary>
public sealed record TailscaleDirectServerStatus(
    bool IsRunning,
    int Port,
    string? BoundIpv4,
    string? DnsName,
    string? DirectHttpUrlForLocal,
    string? DirectDnsUrl,
    string Message,
    DateTimeOffset UpdatedUtc)
{
    public static TailscaleDirectServerStatus Stopped { get; } = new(
        IsRunning: false,
        Port: TailscaleDirectSettings.DefaultPort,
        BoundIpv4: null,
        DnsName: null,
        DirectHttpUrlForLocal: null,
        DirectDnsUrl: null,
        Message: "Servizio diretto Tailscale fermo (0 RAM/CPU).",
        UpdatedUtc: DateTimeOffset.MinValue);
}

public sealed record RemoteRouteStatusSnapshot(
    ActiveRemoteRoute ActiveRoute,
    bool TailscaleDirectEnabled,
    bool TailscaleConnected,
    bool DirectServerRunning,
    bool RenderPollingPausedByDirect,
    string? DirectDnsUrl,
    string? DirectHttpUrlForLocal,
    string? TailscaleDnsName,
    string Summary,
    DateTimeOffset UpdatedUtc)
{
    public string RouteCode => ActiveRoute switch
    {
        ActiveRemoteRoute.TailscaleDirect => "tailscale_direct",
        ActiveRemoteRoute.RenderCloudFallback => "render_cloud",
        _ => "none"
    };
}

public sealed class TailscaleDirectConfigStore
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    public string ConfigDirectory { get; }
    public string SettingsFilePath { get; }

    public TailscaleDirectConfigStore(string? configDirectory = null)
    {
        ConfigDirectory = string.IsNullOrWhiteSpace(configDirectory)
            ? GetDefaultConfigDirectory()
            : configDirectory;
        SettingsFilePath = Path.Combine(ConfigDirectory, "tailscale_direct_config.json");
    }

    public static string GetDefaultConfigDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Grail");
    }

    public TailscaleDirectSettings LoadSettings()
    {
        if (!File.Exists(SettingsFilePath))
        {
            return TailscaleDirectSettings.Default;
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(SettingsFilePath);
            TailscaleDirectSettings? loaded = JsonSerializer.Deserialize<TailscaleDirectSettings>(bytes);
            return loaded is null ? TailscaleDirectSettings.Default : Normalize(loaded);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return TailscaleDirectSettings.Default;
        }
    }

    public void SaveSettings(TailscaleDirectSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        TailscaleDirectSettings normalized = Normalize(settings);
        Directory.CreateDirectory(ConfigDirectory);
        byte[] bytes = Utf8NoBom.GetBytes(JsonSerializer.Serialize(normalized, SerializerOptions));
        string tempPath = SettingsFilePath + ".tmp." + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllBytes(tempPath, bytes);
        File.Move(tempPath, SettingsFilePath, overwrite: true);
    }

    public static TailscaleDirectSettings Normalize(TailscaleDirectSettings raw) => new(
        Enabled: raw.Enabled,
        Port: Math.Clamp(raw.Port, TailscaleDirectSettings.MinPort, TailscaleDirectSettings.MaxPort),
        PreferDirectWhenAvailable: raw.PreferDirectWhenAvailable,
        // Con il servizio diretto attivo, HTTPS via tailscale serve è parte del
        // percorso dashboard: loopback sempre consentito (migrazione config vecchie).
        AllowLoopbackForServe: raw.AllowLoopbackForServe || raw.Enabled);
}
