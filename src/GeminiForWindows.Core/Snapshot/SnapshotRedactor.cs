using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using GeminiForWindows.Core.Security;

namespace GeminiForWindows.Core.Snapshot;

/// <summary>
/// Redacts sensitive data (usernames, personal paths, serials/MACs/secrets, public IPs)
/// from a SystemSnapshot before serialization and persistence.
/// </summary>
public static partial class SnapshotRedactor
{
    public const string RedactedUser = "[REDACTED_USER]";
    public const string RedactedPath = "[REDACTED_PATH]";
    public const string RedactedSerial = "[REDACTED_SERIAL]";
    public const string RedactedMac = "[REDACTED_MAC]";
    public const string RedactedPublicIp = "[REDACTED_PUBLIC_IP]";
    public const string RedactedEmail = "[REDACTED_EMAIL]";

    [GeneratedRegex(@"([A-Za-z]:[\\/]+Users[\\/]+)([^\\/""'\s,;:]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsUserProfilePathRegex();

    [GeneratedRegex(@"([\\/]+Users[\\/]+)([^\\/""'\s,;:]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GenericUsersPathRegex();

    [GeneratedRegex(@"\b[A-Z0-9]{5}(?:-[A-Z0-9]{5}){4}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProductKeyRegex();

    [GeneratedRegex(@"(serial(?:_?number)?|product_?id|product_?key|license_?key|machine_?id|machine_?guid|bios_?serial|disk_?serial|uuid|guid|mac_?address)\s*[:=]\s*[^\s,;""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SerialAssignmentRegex();

    [GeneratedRegex(@"\b(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b", RegexOptions.CultureInvariant)]
    private static partial Regex MacAddressRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"AIza[0-9A-Za-z_-]{20,}", RegexOptions.CultureInvariant)]
    private static partial Regex GoogleApiKeyRegex();

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"(api[_-]?key|password|passwd|secret|token)\s*[:=]\s*[^\s,;""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretAssignmentRegex();

    [GeneratedRegex(@"(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?![\d.])", RegexOptions.CultureInvariant)]
    private static partial Regex Ipv4Regex();

    [GeneratedRegex(@"(?<![0-9A-Fa-f:])(?:[0-9A-Fa-f]{1,4}:){2,7}[0-9A-Fa-f]{0,4}(?:%[A-Za-z0-9._-]+)?(?![0-9A-Fa-f:])", RegexOptions.CultureInvariant)]
    private static partial Regex Ipv6CandidateRegex();

    public static SnapshotRedactionResult Redact(SystemSnapshot snapshot, SnapshotRedactionContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        SnapshotRedactionContext ctx = context ?? SnapshotRedactionContext.CreateFromEnvironment();
        int count = 0;

        string RedactText(string? value, bool redactPublicIps = true)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            (string scrubbed, int delta) = RedactFreeText(value, ctx, redactPublicIps);
            count += delta;
            return scrubbed;
        }

        string? RedactOptionalText(string? value, bool redactPublicIps = true)
        {
            if (string.IsNullOrEmpty(value))
            {
                return value;
            }

            (string scrubbed, int delta) = RedactFreeText(value, ctx, redactPublicIps);
            count += delta;
            return scrubbed;
        }

        string RedactIp(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            (string scrubbed, int delta) = RedactIpAddress(value, ctx);
            count += delta;
            return scrubbed;
        }

        var hardware = new HardwareSnapshot(
            CpuName: RedactText(snapshot.Hardware.CpuName),
            Architecture: RedactText(snapshot.Hardware.Architecture, redactPublicIps: false),
            LogicalProcessors: snapshot.Hardware.LogicalProcessors,
            TotalMemoryMb: snapshot.Hardware.TotalMemoryMb,
            AvailableMemoryMb: snapshot.Hardware.AvailableMemoryMb,
            Gpus: snapshot.Hardware.Gpus.Select(g => RedactText(g)).ToArray());

        var windowsBuild = new WindowsBuildSnapshot(
            OsDescription: RedactText(snapshot.WindowsBuild.OsDescription, redactPublicIps: false),
            ProductName: RedactText(snapshot.WindowsBuild.ProductName, redactPublicIps: false),
            EditionId: RedactText(snapshot.WindowsBuild.EditionId, redactPublicIps: false),
            DisplayVersion: RedactText(snapshot.WindowsBuild.DisplayVersion, redactPublicIps: false),
            CurrentBuild: RedactText(snapshot.WindowsBuild.CurrentBuild, redactPublicIps: false),
            Ubr: snapshot.WindowsBuild.Ubr,
            OsVersion: RedactText(snapshot.WindowsBuild.OsVersion, redactPublicIps: false),
            UptimeMinutes: snapshot.WindowsBuild.UptimeMinutes);

        var drivers = snapshot.Drivers
            .Select(d => new DriverSnapshot(
                Name: RedactText(d.Name),
                DisplayName: RedactText(d.DisplayName),
                Status: RedactText(d.Status, redactPublicIps: false),
                ServiceType: RedactText(d.ServiceType, redactPublicIps: false),
                StartType: RedactText(d.StartType, redactPublicIps: false),
                ImagePath: RedactOptionalText(d.ImagePath)))
            .ToArray();

        var apps = snapshot.InstalledApps
            .Select(a => new InstalledAppSnapshot(
                Name: RedactText(a.Name),
                Version: RedactText(a.Version, redactPublicIps: false),
                Publisher: RedactText(a.Publisher),
                InstallDate: RedactOptionalText(a.InstallDate, redactPublicIps: false)))
            .ToArray();

        var services = snapshot.Services
            .Select(s => new ServiceSnapshot(
                Name: RedactText(s.Name),
                DisplayName: RedactText(s.DisplayName),
                Status: RedactText(s.Status, redactPublicIps: false),
                StartType: RedactText(s.StartType, redactPublicIps: false)))
            .ToArray();

        var network = snapshot.Network
            .Select(n => new NetworkInterfaceSnapshot(
                Name: RedactText(n.Name),
                Description: RedactText(n.Description),
                InterfaceType: RedactText(n.InterfaceType, redactPublicIps: false),
                OperationalStatus: RedactText(n.OperationalStatus, redactPublicIps: false),
                SpeedMbps: n.SpeedMbps,
                IpAddresses: n.IpAddresses.Select(RedactIp).ToArray(),
                GatewayAddresses: n.GatewayAddresses.Select(RedactIp).ToArray(),
                DnsAddresses: n.DnsAddresses.Select(RedactIp).ToArray()))
            .ToArray();

        var disks = snapshot.Disks
            .Select(d => new DiskSnapshot(
                Name: RedactText(d.Name, redactPublicIps: false),
                DriveType: RedactText(d.DriveType, redactPublicIps: false),
                Format: RedactText(d.Format, redactPublicIps: false),
                TotalGb: d.TotalGb,
                FreeGb: d.FreeGb,
                UsedPercent: d.UsedPercent))
            .ToArray();

        var recentErrors = snapshot.RecentErrors
            .Select(e => new RecentErrorSnapshot(
                LogName: RedactText(e.LogName, redactPublicIps: false),
                TimeUtc: e.TimeUtc,
                Level: RedactText(e.Level, redactPublicIps: false),
                Source: RedactText(e.Source),
                EventId: e.EventId,
                Message: RedactText(e.Message)))
            .ToArray();

        var redactedSnapshot = new SystemSnapshot(
            SchemaVersion: snapshot.SchemaVersion,
            SnapshotId: snapshot.SnapshotId,
            CapturedUtc: snapshot.CapturedUtc,
            AppVersion: snapshot.AppVersion,
            Redacted: true,
            Hardware: hardware,
            WindowsBuild: windowsBuild,
            Drivers: drivers,
            InstalledApps: apps,
            Services: services,
            Network: network,
            Disks: disks,
            RecentErrors: recentErrors);

        return new SnapshotRedactionResult(redactedSnapshot, count);
    }

    public static (string Text, int Redactions) RedactIpAddress(string rawAddress, SnapshotRedactionContext? context = null)
    {
        if (string.IsNullOrWhiteSpace(rawAddress))
        {
            return (string.Empty, 0);
        }

        string trimmed = rawAddress.Trim();
        int zoneIndex = trimmed.IndexOf('%');
        string candidate = zoneIndex > 0 ? trimmed[..zoneIndex] : trimmed;

        if (IPAddress.TryParse(candidate, out IPAddress? ip))
        {
            return IsPublicIpAddress(ip)
                ? (RedactedPublicIp, 1)
                : (trimmed, 0);
        }

        return RedactFreeText(trimmed, context ?? SnapshotRedactionContext.CreateFromEnvironment(), redactPublicIps: true);
    }

    public static (string Text, int Redactions) RedactFreeText(
        string text,
        SnapshotRedactionContext context,
        bool redactPublicIps = true)
    {
        if (string.IsNullOrEmpty(text))
        {
            return (string.Empty, 0);
        }

        string result = text;
        int count = 0;

        // 1. Extra sensitive literals (e.g. active API key or custom secrets).
        if (context.ExtraSensitiveValues is not null)
        {
            foreach (string extra in context.ExtraSensitiveValues)
            {
                if (!string.IsNullOrWhiteSpace(extra) && extra.Trim().Length >= 4)
                {
                    result = ReplaceLiteral(result, extra.Trim(), SecretRedactor.Placeholder, ref count);
                }
            }
        }

        // 2. Explicit user profile path (both Windows backslash and forward-slash forms).
        if (!string.IsNullOrWhiteSpace(context.UserProfilePath))
        {
            string profilePath = context.UserProfilePath.Trim().TrimEnd('\\', '/');
            if (profilePath.Length >= 4)
            {
                result = ReplaceLiteral(result, profilePath, RedactedPath, ref count);
                string forwardPath = profilePath.Replace('\\', '/');
                if (!string.Equals(forwardPath, profilePath, StringComparison.Ordinal))
                {
                    result = ReplaceLiteral(result, forwardPath, RedactedPath, ref count);
                }
            }
        }

        // 3. Generic Windows/POSIX user profile paths (covers other accounts too).
        result = ReplaceRegex(result, WindowsUserProfilePathRegex(), m =>
        {
            string userSegment = m.Groups[2].Value;
            if (string.Equals(userSegment, RedactedUser, StringComparison.Ordinal) ||
                string.Equals(userSegment, "Public", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(userSegment, "Default", StringComparison.OrdinalIgnoreCase))
            {
                return m.Value;
            }

            return m.Groups[1].Value + RedactedUser;
        }, ref count);

        result = ReplaceRegex(result, GenericUsersPathRegex(), m =>
        {
            string userSegment = m.Groups[2].Value;
            if (string.Equals(userSegment, RedactedUser, StringComparison.Ordinal) ||
                string.Equals(userSegment, "Public", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(userSegment, "Default", StringComparison.OrdinalIgnoreCase))
            {
                return m.Value;
            }

            return m.Groups[1].Value + RedactedUser;
        }, ref count);

        // 4. Domain\User and standalone username (case-insensitive, word-bounded).
        if (!string.IsNullOrWhiteSpace(context.UserName))
        {
            string user = context.UserName.Trim();
            if (!string.IsNullOrWhiteSpace(context.UserDomainName))
            {
                string domainUser = $"{context.UserDomainName.Trim()}\\{user}";
                result = ReplaceLiteral(result, domainUser, RedactedUser, ref count);
            }

            if (user.Length >= 3)
            {
                var userRegex = new Regex(
                    $@"(?<![A-Za-z0-9_]){Regex.Escape(user)}(?![A-Za-z0-9_])",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                result = ReplaceRegex(result, userRegex, _ => RedactedUser, ref count);
            }
        }

        // 5. Emails, secrets, serials, product keys, MAC addresses.
        result = ReplaceRegex(result, EmailRegex(), _ => RedactedEmail, ref count);
        result = ReplaceRegex(result, GoogleApiKeyRegex(), _ => SecretRedactor.Placeholder, ref count);
        result = ReplaceRegex(result, BearerTokenRegex(), _ => SecretRedactor.Placeholder, ref count);
        result = ReplaceRegex(result, SecretAssignmentRegex(), m => m.Groups[1].Value + "=" + SecretRedactor.Placeholder, ref count);
        result = ReplaceRegex(result, ProductKeyRegex(), _ => RedactedSerial, ref count);
        result = ReplaceRegex(result, SerialAssignmentRegex(), m => m.Groups[1].Value + "=" + RedactedSerial, ref count);
        result = ReplaceRegex(result, MacAddressRegex(), _ => RedactedMac, ref count);

        // 6. Public IPv4 and IPv6 addresses in free text.
        if (redactPublicIps)
        {
            result = ReplaceRegex(result, Ipv4Regex(), m =>
            {
                if (IPAddress.TryParse(m.Value, out IPAddress? ip) && IsPublicIpAddress(ip))
                {
                    return RedactedPublicIp;
                }

                return m.Value;
            }, ref count);

            result = ReplaceRegex(result, Ipv6CandidateRegex(), m =>
            {
                string raw = m.Value;
                int zoneIdx = raw.IndexOf('%');
                string withoutZone = zoneIdx > 0 ? raw[..zoneIdx] : raw;
                if (withoutZone.Contains(':') &&
                    IPAddress.TryParse(withoutZone, out IPAddress? ip) &&
                    ip.AddressFamily == AddressFamily.InterNetworkV6 &&
                    IsPublicIpAddress(ip))
                {
                    return RedactedPublicIp;
                }

                return raw;
            }, ref count);
        }

        return (result, count);
    }

    public static bool IsPublicIpAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = address.GetAddressBytes();
            // 0.0.0.0/8 (unspecified/current network)
            if (b[0] == 0) return false;
            // 10.0.0.0/8 (RFC 1918)
            if (b[0] == 10) return false;
            // 100.64.0.0/10 (CGNAT RFC 6598)
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return false;
            // 127.0.0.0/8 (loopback)
            if (b[0] == 127) return false;
            // 169.254.0.0/16 (link-local APIPA)
            if (b[0] == 169 && b[1] == 254) return false;
            // 172.16.0.0/12 (RFC 1918)
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;
            // 192.168.0.0/16 (RFC 1918)
            if (b[0] == 192 && b[1] == 168) return false;
            // 224.0.0.0/4 multicast & 240.0.0.0/4 reserved/broadcast
            if (b[0] >= 224) return false;

            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (IPAddress.IsLoopback(address) ||
                address.Equals(IPAddress.IPv6None) ||
                address.Equals(IPAddress.IPv6Any) ||
                address.IsIPv6LinkLocal ||
                address.IsIPv6SiteLocal ||
                address.IsIPv6Multicast)
            {
                return false;
            }

            byte[] b = address.GetAddressBytes();
            // fc00::/7 (Unique Local Address)
            if ((b[0] & 0xFE) == 0xFC)
            {
                return false;
            }

            // fe80::/10 (Link-local)
            if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80)
            {
                return false;
            }

            // ff00::/8 (Multicast)
            if (b[0] == 0xFF)
            {
                return false;
            }

            return true;
        }

        return false;
    }

    private static string ReplaceLiteral(string input, string target, string replacement, ref int count)
    {
        int idx = input.IndexOf(target, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return input;
        }

        int replacements = 0;
        var sb = new System.Text.StringBuilder(input.Length);
        int pos = 0;
        while (idx >= 0)
        {
            sb.Append(input, pos, idx - pos);
            sb.Append(replacement);
            replacements++;
            pos = idx + target.Length;
            idx = input.IndexOf(target, pos, StringComparison.OrdinalIgnoreCase);
        }

        sb.Append(input, pos, input.Length - pos);
        count += replacements;
        return sb.ToString();
    }

    private static string ReplaceRegex(string input, Regex regex, MatchEvaluator evaluator, ref int count)
    {
        int localCount = 0;
        string replaced = regex.Replace(input, match =>
        {
            string replacement = evaluator(match);
            if (!string.Equals(replacement, match.Value, StringComparison.Ordinal))
            {
                localCount++;
            }

            return replacement;
        });
        count += localCount;
        return replaced;
    }
}

