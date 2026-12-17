using System.Globalization;

namespace Grail.Core.Power;

public enum WolWindowsStatus
{
    Unknown,
    Enabled,
    Partial,
    Disabled
}

/// <summary>
/// Local-only snapshot of the active network adapter and Windows Wake-on-LAN settings.
/// MAC address and local IP are strictly for local display/copy in Guided Settings and
/// must never be persisted to the repo, logged to audit tables, or sent to the backend.
/// </summary>
public sealed record WakeOnLanNetworkInfo(
    bool HasActiveAdapter,
    string AdapterName,
    string AdapterDescription,
    string ConnectionType,
    bool IsEthernet,
    string? MacAddress,
    string? LocalIpAddress,
    WolWindowsStatus WindowsWolStatus,
    string WindowsWolDetail,
    bool? FastStartupEnabled,
    string FastStartupDetail);

public interface IWakeOnLanInspector
{
    WakeOnLanNetworkInfo Inspect();
}

/// <summary>
/// Pure evaluation helpers for Wake-on-LAN adapter properties (testable without Windows registry/NICs).
/// </summary>
public static class WakeOnLanEvaluator
{
    public const int PnpDisableWakeMask = 0x10;
    public const int PnpWakeOnMagicPacketOnlyMask = 0x100;

    public static string? FormatMacAddress(byte[]? physicalAddressBytes)
    {
        if (physicalAddressBytes is null || physicalAddressBytes.Length != 6)
        {
            return null;
        }

        if (physicalAddressBytes.All(static b => b == 0))
        {
            return null;
        }

        return string.Join(':', physicalAddressBytes.Select(static b => b.ToString("X2", CultureInfo.InvariantCulture)));
    }

    public static (WolWindowsStatus Status, string Detail) EvaluateWindowsWol(
        string? wakeOnMagicPacket,
        string? enablePme,
        int? pnpCapabilities,
        bool isEthernet)
    {
        string? normalizedMagic = wakeOnMagicPacket?.Trim();
        string? normalizedPme = enablePme?.Trim();

        bool? magicEnabled = ParseFlag(normalizedMagic);
        bool? pmeEnabled = ParseFlag(normalizedPme);
        bool? pnpWakeDisabled = pnpCapabilities.HasValue
            ? (pnpCapabilities.Value & PnpDisableWakeMask) != 0
            : null;
        bool? pnpMagicOnly = pnpCapabilities.HasValue
            ? (pnpCapabilities.Value & PnpWakeOnMagicPacketOnlyMask) != 0
            : null;

        string mediaNote = isEthernet
            ? string.Empty
            : " Nota: su Wi-Fi il risveglio remoto spesso non è supportato dalla scheda o dal router; il cavo Ethernet è più affidabile.";

        if (magicEnabled == false || pmeEnabled == false || pnpWakeDisabled == true)
        {
            return (
                WolWindowsStatus.Disabled,
                "Wake-on-LAN risulta disabilitato nelle proprietà della scheda di rete Windows. Attiva il risveglio e il Magic Packet in Gestione dispositivi." + mediaNote);
        }

        if (pnpMagicOnly == true || (magicEnabled == true && pnpWakeDisabled != true))
        {
            return (
                WolWindowsStatus.Enabled,
                "Wake-on-LAN risulta abilitato in Windows (riattivazione con Magic Packet attiva). Ricorda di verificarlo anche nel BIOS/UEFI." + mediaNote);
        }

        if (pnpCapabilities.HasValue || pmeEnabled == true)
        {
            return (
                WolWindowsStatus.Partial,
                "La scheda usa impostazioni predefinite Windows: controlla in Gestione dispositivi > Risparmio energia che entrambe le spunte di riattivazione e Magic Packet siano attive." + mediaNote);
        }

        return (
            WolWindowsStatus.Unknown,
            "Impossibile leggere lo stato Wake-on-LAN dal registro Windows per questa scheda. Verifica manualmente in Gestione dispositivi." + mediaNote);
    }

    public static (bool? Enabled, string Detail) EvaluateFastStartup(int? hiberbootEnabled)
    {
        return hiberbootEnabled switch
        {
            1 => (true, "Attivo: può impedire il risveglio da PC spento/ibernazione. Se il risveglio non parte, disattivalo dal Pannello di controllo."),
            0 => (false, "Disattivato (consigliato per il risveglio remoto)."),
            _ => (null, "Non verificabile automaticamente. Controlla in Pannello di controllo > Opzioni risparmio energia.")
        };
    }

    public static bool IsLikelyVirtualAdapter(string? name, string? description)
    {
        string combined = $"{name} {description}";
        string[] virtualTokens =
        [
            "vEthernet",
            "Hyper-V",
            "VirtualBox",
            "VMware",
            "TAP-Windows",
            "WireGuard",
            "Tailscale",
            "ZeroTier",
            "Npcap",
            "Loopback",
            "Wintun",
            "Bluetooth"
        ];

        return virtualTokens.Any(token => combined.Contains(token, StringComparison.OrdinalIgnoreCase));
    }

    private static bool? ParseFlag(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (value is "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("enabled", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (value is "0" || value.Equals("false", StringComparison.OrdinalIgnoreCase) || value.Equals("disabled", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return null;
    }
}
