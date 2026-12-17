using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Grail.Core.Power;
using Microsoft.Win32;

namespace Grail.Tools.Actions;

/// <summary>
/// Read-only Windows inspector for the active network adapter, MAC address, local IP,
/// NDIS Wake-on-LAN registry properties, and Fast Startup (HiberbootEnabled).
/// Requires no elevated privileges and launches no shell.
/// </summary>
public sealed class WindowsWakeOnLanInspector : IWakeOnLanInspector
{
    private const string NetworkClassRegistryPath = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";
    private const string SessionManagerPowerPath = @"SYSTEM\CurrentControlSet\Control\Session Manager\Power";

    public WakeOnLanNetworkInfo Inspect()
    {
        int? hiberboot = ReadHiberbootEnabled();
        (bool? fastStartupEnabled, string fastStartupDetail) = WakeOnLanEvaluator.EvaluateFastStartup(hiberboot);

        NetworkInterface? adapter = SelectBestActiveAdapter();
        if (adapter is null)
        {
            return new WakeOnLanNetworkInfo(
                HasActiveAdapter: false,
                AdapterName: "Nessuna scheda attiva",
                AdapterDescription: string.Empty,
                ConnectionType: "Nessuna",
                IsEthernet: false,
                MacAddress: null,
                LocalIpAddress: null,
                WindowsWolStatus: WolWindowsStatus.Unknown,
                WindowsWolDetail: "Nessuna scheda di rete attiva rilevata. Collega il PC alla rete (meglio via cavo Ethernet) e aggiorna.",
                FastStartupEnabled: fastStartupEnabled,
                FastStartupDetail: fastStartupDetail);
        }

        bool isEthernet = adapter.NetworkInterfaceType is NetworkInterfaceType.Ethernet
            or NetworkInterfaceType.GigabitEthernet
            or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.FastEthernetFx;
        string connectionType = isEthernet
            ? "Ethernet"
            : (adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "Altro");

        string? mac = WakeOnLanEvaluator.FormatMacAddress(adapter.GetPhysicalAddress()?.GetAddressBytes());
        string? localIp = ResolveLocalIp(adapter);

        (string? wakeOnMagicPacket, string? enablePme, int? pnpCapabilities) = ReadAdapterWolProperties(adapter.Id);
        (WolWindowsStatus wolStatus, string wolDetail) = WakeOnLanEvaluator.EvaluateWindowsWol(
            wakeOnMagicPacket,
            enablePme,
            pnpCapabilities,
            isEthernet);

        return new WakeOnLanNetworkInfo(
            HasActiveAdapter: true,
            AdapterName: adapter.Name,
            AdapterDescription: adapter.Description,
            ConnectionType: connectionType,
            IsEthernet: isEthernet,
            MacAddress: mac,
            LocalIpAddress: localIp,
            WindowsWolStatus: wolStatus,
            WindowsWolDetail: wolDetail,
            FastStartupEnabled: fastStartupEnabled,
            FastStartupDetail: fastStartupDetail);
    }

    private static NetworkInterface? SelectBestActiveAdapter()
    {
        NetworkInterface[] all;
        try
        {
            all = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch
        {
            return null;
        }

        return all
            .Where(static nic =>
                nic.OperationalStatus == OperationalStatus.Up &&
                nic.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                nic.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
            .OrderByDescending(ScoreAdapter)
            .FirstOrDefault();
    }

    private static int ScoreAdapter(NetworkInterface nic)
    {
        int score = 0;

        if (!WakeOnLanEvaluator.IsLikelyVirtualAdapter(nic.Name, nic.Description))
        {
            score += 100;
        }

        if (nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet
            or NetworkInterfaceType.GigabitEthernet
            or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.FastEthernetFx)
        {
            score += 50;
        }
        else if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
        {
            score += 25;
        }

        if (WakeOnLanEvaluator.FormatMacAddress(nic.GetPhysicalAddress()?.GetAddressBytes()) is not null)
        {
            score += 20;
        }

        try
        {
            IPInterfaceProperties props = nic.GetIPProperties();
            if (props.GatewayAddresses.Any(static g => g.Address.AddressFamily == AddressFamily.InterNetwork))
            {
                score += 40;
            }

            if (props.UnicastAddresses.Any(static u => u.Address.AddressFamily == AddressFamily.InterNetwork))
            {
                score += 10;
            }
        }
        catch
        {
            // Ignore property read failures on exotic adapters.
        }

        return score;
    }

    private static string? ResolveLocalIp(NetworkInterface adapter)
    {
        try
        {
            IPInterfaceProperties props = adapter.GetIPProperties();
            UnicastIPAddressInformation? ipv4 = props.UnicastAddresses
                .FirstOrDefault(static u => u.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(u.Address));
            if (ipv4 is not null)
            {
                return ipv4.Address.ToString();
            }

            UnicastIPAddressInformation? ipv6 = props.UnicastAddresses
                .FirstOrDefault(static u => u.Address.AddressFamily == AddressFamily.InterNetworkV6 && !u.Address.IsIPv6LinkLocal && !IPAddress.IsLoopback(u.Address));
            return ipv6?.Address.ToString();
        }
        catch
        {
            return null;
        }
    }

    private static (string? WakeOnMagicPacket, string? EnablePme, int? PnpCapabilities) ReadAdapterWolProperties(string? netCfgInstanceId)
    {
        if (string.IsNullOrWhiteSpace(netCfgInstanceId))
        {
            return (null, null, null);
        }

        try
        {
            using RegistryKey? classKey = Registry.LocalMachine.OpenSubKey(NetworkClassRegistryPath, writable: false);
            if (classKey is null)
            {
                return (null, null, null);
            }

            foreach (string subKeyName in classKey.GetSubKeyNames())
            {
                try
                {
                    using RegistryKey? subKey = classKey.OpenSubKey(subKeyName, writable: false);
                    if (subKey is null)
                    {
                        continue;
                    }

                    string? instanceId = subKey.GetValue("NetCfgInstanceId") as string;
                    if (!string.Equals(instanceId, netCfgInstanceId, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string? wakeOnMagicPacket = subKey.GetValue("*WakeOnMagicPacket")?.ToString();
                    string? enablePme = subKey.GetValue("EnablePME")?.ToString();
                    int? pnpCapabilities = subKey.GetValue("PnPCapabilities") is int pnp ? pnp : null;
                    return (wakeOnMagicPacket, enablePme, pnpCapabilities);
                }
                catch
                {
                    // Skip unreadable subkeys.
                }
            }
        }
        catch
        {
            // Registry unavailable or access denied; degrade cleanly to Unknown.
        }

        return (null, null, null);
    }

    private static int? ReadHiberbootEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(SessionManagerPowerPath, writable: false);
            return key?.GetValue("HiberbootEnabled") is int val ? val : null;
        }
        catch
        {
            return null;
        }
    }
}
