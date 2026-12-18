using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Grail.Core.Integrations;

public enum TailscaleConnectionState
{
    NotInstalled,
    Stopped,
    NeedsLogin,
    Connected,
    Error
}

public sealed record TailscaleStatusSnapshot(
    bool IsInstalled,
    bool IsConnected,
    TailscaleConnectionState State,
    string BackendState,
    string? ExecutablePath,
    string? DeviceDnsName,
    string Summary,
    DateTimeOffset CheckedUtc,
    string? TailscaleIpv4 = null,
    string? MagicDnsSuffix = null,
    bool? HttpsCertificatesEnabled = null);

public sealed record TailscaleServeResult(
    bool IsSuccess,
    int HttpsPort,
    string Message);

public sealed record TailscaleInstallResult(
    bool IsSuccess,
    bool LaunchedExternalBrowser,
    string Method,
    string Message);

public sealed record TailscaleCommandOutput(
    bool Started,
    int ExitCode,
    string StdOut,
    string StdErr);

public interface ITailscaleProcessRunner
{
    string? FindTailscaleExecutable();
    string? FindWingetExecutable();
    Task<TailscaleCommandOutput> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken);
    bool OpenDownloadPage(string url);
}

public sealed class SystemTailscaleProcessRunner : ITailscaleProcessRunner
{
    public string? FindTailscaleExecutable()
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string[] candidates =
        [
            Path.Combine(programFiles, "Tailscale", "tailscale.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Tailscale", "tailscale.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tailscale", "tailscale.exe")
        ];

        foreach (string path in candidates)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                return path;
            }
        }

        return FindOnPath("tailscale.exe");
    }

    public string? FindWingetExecutable() => FindOnPath("winget.exe");

    public async Task<TailscaleCommandOutput> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (string arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        try
        {
            using var process = Process.Start(psi);
            if (process is null)
            {
                return new TailscaleCommandOutput(false, -1, string.Empty, "Impossibile avviare il processo.");
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);

            Task<string> stdOutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            Task<string> stdErrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // Best-effort process cleanup.
                }

                return new TailscaleCommandOutput(true, -1, string.Empty, "Comando scaduto (timeout).");
            }

            string stdOut = await stdOutTask.ConfigureAwait(false);
            string stdErr = await stdErrTask.ConfigureAwait(false);
            return new TailscaleCommandOutput(true, process.ExitCode, stdOut, stdErr);
        }
        catch (Exception ex)
        {
            return new TailscaleCommandOutput(false, -1, string.Empty, ex.Message);
        }
    }

    public bool OpenDownloadPage(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? FindOnPath(string exeName)
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                string candidate = Path.Combine(dir, exeName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch
            {
                // Ignore invalid PATH entries.
            }
        }

        return null;
    }
}

/// <summary>
/// Genuine integration with Tailscale CLI (free personal tier) for private PC-to-phone dashboard access
/// without exposing ports to the public internet. Reports honest status when Tailscale is absent and
/// provides opt-in guided/automatic installation via winget or official download page.
/// Never invokes a free shell and never leaks raw Tailscale IPv4 addresses to remote summaries.
/// </summary>
public sealed class TailscaleService
{
    public const string OfficialDownloadUrl = "https://tailscale.com/download/windows";
    public const string WingetPackageId = "Tailscale.Tailscale";

    private readonly ITailscaleProcessRunner _runner;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _gate = new();
    private TailscaleStatusSnapshot? _lastStatus;

    public TailscaleService(
        ITailscaleProcessRunner? runner = null,
        TimeProvider? timeProvider = null)
    {
        _runner = runner ?? new SystemTailscaleProcessRunner();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public TailscaleStatusSnapshot? LastKnownStatus
    {
        get
        {
            lock (_gate)
            {
                return _lastStatus;
            }
        }
    }

    public async Task<TailscaleStatusSnapshot> CheckStatusAsync(CancellationToken cancellationToken = default)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        string? exe = _runner.FindTailscaleExecutable();
        if (string.IsNullOrWhiteSpace(exe))
        {
            return SaveStatus(new TailscaleStatusSnapshot(
                IsInstalled: false,
                IsConnected: false,
                State: TailscaleConnectionState.NotInstalled,
                BackendState: "NotInstalled",
                ExecutablePath: null,
                DeviceDnsName: null,
                Summary: "Tailscale non è installato su questo PC. Puoi installarlo per accedere alla dashboard in rete privata senza esporre porte su internet.",
                CheckedUtc: nowUtc));
        }

        TailscaleCommandOutput output = await _runner
            .RunAsync(exe, ["status", "--json"], TimeSpan.FromSeconds(5), cancellationToken)
            .ConfigureAwait(false);

        if (!output.Started)
        {
            return SaveStatus(new TailscaleStatusSnapshot(
                IsInstalled: true,
                IsConnected: false,
                State: TailscaleConnectionState.Error,
                BackendState: "Unavailable",
                ExecutablePath: exe,
                DeviceDnsName: null,
                Summary: "Tailscale è installato ma non risponde al controllo di stato.",
                CheckedUtc: nowUtc));
        }

        if (TryParseStatusJson(output.StdOut, out string backendState, out bool selfOnline, out string? dnsName, out string? tailscaleIpv4, out string? magicDnsSuffix, out bool? httpsCertificatesEnabled))
        {
            bool connected = string.Equals(backendState, "Running", StringComparison.OrdinalIgnoreCase) && selfOnline;
            TailscaleConnectionState state = backendState.ToLowerInvariant() switch
            {
                "running" when selfOnline => TailscaleConnectionState.Connected,
                "running" => TailscaleConnectionState.Stopped,
                "needslogin" or "needsmachineauth" => TailscaleConnectionState.NeedsLogin,
                "stopped" or "nostate" => TailscaleConnectionState.Stopped,
                _ => TailscaleConnectionState.Stopped
            };

            string summary = state switch
            {
                TailscaleConnectionState.Connected =>
                    "Rete privata Tailscale connessa e pronta per accesso privato PC/telefono.",
                TailscaleConnectionState.NeedsLogin =>
                    "Tailscale installato ma richiede accesso al tuo account (apri Tailscale nella barra di sistema).",
                TailscaleConnectionState.Stopped =>
                    "Tailscale installato ma al momento spento o scollegato.",
                _ =>
                    $"Tailscale installato (stato: {backendState})."
            };

            return SaveStatus(new TailscaleStatusSnapshot(
                IsInstalled: true,
                IsConnected: connected,
                State: state,
                BackendState: backendState,
                ExecutablePath: exe,
                DeviceDnsName: dnsName,
                Summary: summary,
                CheckedUtc: nowUtc,
                TailscaleIpv4: tailscaleIpv4,
                MagicDnsSuffix: magicDnsSuffix,
                HttpsCertificatesEnabled: httpsCertificatesEnabled));
        }

        string combined = $"{output.StdOut} {output.StdErr}".ToLowerInvariant();
        if (combined.Contains("logged out", StringComparison.Ordinal) ||
            combined.Contains("needs login", StringComparison.Ordinal))
        {
            return SaveStatus(new TailscaleStatusSnapshot(
                IsInstalled: true,
                IsConnected: false,
                State: TailscaleConnectionState.NeedsLogin,
                BackendState: "NeedsLogin",
                ExecutablePath: exe,
                DeviceDnsName: null,
                Summary: "Tailscale è installato ma devi accedere al tuo account Tailscale.",
                CheckedUtc: nowUtc));
        }

        return SaveStatus(new TailscaleStatusSnapshot(
            IsInstalled: true,
            IsConnected: false,
            State: TailscaleConnectionState.Stopped,
            BackendState: "Stopped",
            ExecutablePath: exe,
            DeviceDnsName: null,
            Summary: "Tailscale è installato ma il servizio non è attivo al momento.",
            CheckedUtc: nowUtc));
    }

    /// <summary>
    /// Espone il servizio locale Grail in HTTPS sul nome MagicDNS con
    /// `tailscale serve`, così la dashboard HTTPS può chiamarlo diretto.
    /// Legge prima `serve status --json`: non sostituisce mai un'entry di
    /// un altro programma (443 occupata -> prova 8443, poi 10000).
    /// </summary>
    public async Task<TailscaleServeResult> EnsureServeHttpsAsync(
        int localPort,
        CancellationToken cancellationToken = default)
    {
        string? exe = _runner.FindTailscaleExecutable();
        if (string.IsNullOrWhiteSpace(exe))
        {
            return new TailscaleServeResult(false, 0, "Tailscale non installato: HTTPS diretto non attivabile.");
        }

        string target = $"http://127.0.0.1:{localPort}";
        string lastDetail = string.Empty;
        Dictionary<int, string> existing = await ReadServeProxiesAsync(exe, cancellationToken).ConfigureAwait(false);
        foreach (int httpsPort in new[] { 443, 8443, 10000 })
        {
            if (existing.TryGetValue(httpsPort, out string? proxy))
            {
                if (string.Equals(proxy.TrimEnd('/'), target, StringComparison.OrdinalIgnoreCase))
                {
                    return new TailscaleServeResult(true, httpsPort,
                        $"HTTPS Tailscale già pronto sulla porta {httpsPort}.");
                }
                continue; // Porta di un altro programma: non toccarla.
            }

            TailscaleCommandOutput output = await _runner.RunAsync(
                exe,
                ["serve", "--bg", $"--https={httpsPort}", target],
                TimeSpan.FromSeconds(20),
                cancellationToken).ConfigureAwait(false);
            if (output.Started && output.ExitCode == 0)
            {
                // fix-4: exit 0 non basta, verifica che l'entry esista davvero.
                Dictionary<int, string> after = await ReadServeProxiesAsync(exe, cancellationToken).ConfigureAwait(false);
                if (after.TryGetValue(httpsPort, out string? verified) &&
                    string.Equals(verified.TrimEnd('/'), target, StringComparison.OrdinalIgnoreCase))
                {
                    return new TailscaleServeResult(true, httpsPort,
                        $"HTTPS Tailscale automatico attivo sulla porta {httpsPort}.");
                }
                lastDetail = $"comando riuscito ma entry Serve non presente nello stato (porta {httpsPort})";
                continue;
            }

            string detail = (output.StdErr + " " + output.StdOut).Trim();
            lastDetail = detail.Length > 0 ? detail[..Math.Min(detail.Length, 220)] : "comando non riuscito";
            // fix-4: prova anche 8443/10000 invece di fermarsi alla prima porta.
            continue;
        }

        return new TailscaleServeResult(false, 0,
            lastDetail.Length > 0
                ? $"HTTPS Tailscale non attivato automaticamente: {lastDetail} Controlla in Tailscale: MagicDNS e certificati HTTPS abilitati, e che Grail possa eseguire tailscale serve senza permessi amministratore."
                : "Porte HTTPS Tailscale 443, 8443 e 10000 già usate da altri programmi: non le ho toccate.");
    }

    /// <summary>Rimuove solo l'entry Serve che punta al servizio locale Grail.</summary>
    public async Task DisableServeHttpsAsync(
        int localPort,
        CancellationToken cancellationToken = default)
    {
        string? exe = _runner.FindTailscaleExecutable();
        if (string.IsNullOrWhiteSpace(exe))
        {
            return;
        }

        string target = $"http://127.0.0.1:{localPort}";
        Dictionary<int, string> existing = await ReadServeProxiesAsync(exe, cancellationToken).ConfigureAwait(false);
        foreach ((int httpsPort, string proxy) in existing)
        {
            if (string.Equals(proxy.TrimEnd('/'), target, StringComparison.OrdinalIgnoreCase))
            {
                await _runner.RunAsync(
                    exe,
                    ["serve", $"--https={httpsPort}", "off"],
                    TimeSpan.FromSeconds(15),
                    cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<Dictionary<int, string>> ReadServeProxiesAsync(
        string exe,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<int, string>();
        TailscaleCommandOutput output = await _runner.RunAsync(
            exe, ["serve", "status", "--json"], TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        if (!output.Started || string.IsNullOrWhiteSpace(output.StdOut))
        {
            return result;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(output.StdOut);
            CollectServeProxies(doc.RootElement, result);
        }
        catch (JsonException)
        {
            // Status non leggibile: fail-safe, nessuna porta risulta libera
            // solo se il comando serve poi fallisce con messaggio chiaro.
        }
        return result;
    }

    private static void CollectServeProxies(JsonElement element, Dictionary<int, string> result)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty prop in element.EnumerateObject())
            {
                // Chiavi tipo "nome-pc.tailXXXX.ts.net:443" con Handlers/Proxy dentro.
                int colon = prop.Name.LastIndexOf(':');
                if (colon > 0 && int.TryParse(prop.Name[(colon + 1)..], out int port))
                {
                    string? proxy = FindProxyValue(prop.Value);
                    if (!string.IsNullOrWhiteSpace(proxy))
                    {
                        result[port] = proxy;
                    }
                }
                CollectServeProxies(prop.Value, result);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                CollectServeProxies(item, result);
            }
        }
    }

    private static string? FindProxyValue(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty prop in element.EnumerateObject())
            {
                if (string.Equals(prop.Name, "Proxy", StringComparison.OrdinalIgnoreCase) &&
                    prop.Value.ValueKind == JsonValueKind.String)
                {
                    return prop.Value.GetString();
                }
                string? nested = FindProxyValue(prop.Value);
                if (!string.IsNullOrWhiteSpace(nested))
                {
                    return nested;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                string? nested = FindProxyValue(item);
                if (!string.IsNullOrWhiteSpace(nested))
                {
                    return nested;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Opt-in guided/automatic installation of Tailscale via Windows official winget package manager,
    /// falling back to opening the official Tailscale download page if winget is unavailable.
    /// </summary>
    public async Task<TailscaleInstallResult> InstallGuidedAsync(CancellationToken cancellationToken = default)
    {
        string? existing = _runner.FindTailscaleExecutable();
        if (!string.IsNullOrWhiteSpace(existing))
        {
            await CheckStatusAsync(cancellationToken).ConfigureAwait(false);
            return new TailscaleInstallResult(
                IsSuccess: true,
                LaunchedExternalBrowser: false,
                Method: "already_installed",
                Message: "Tailscale è già installato su questo PC. Aprilo dalla barra di sistema per collegarti.");
        }

        string? winget = _runner.FindWingetExecutable();
        if (!string.IsNullOrWhiteSpace(winget))
        {
            TailscaleCommandOutput installOut = await _runner.RunAsync(
                winget,
                [
                    "install",
                    "--id", WingetPackageId,
                    "--exact",
                    "--accept-package-agreements",
                    "--accept-source-agreements"
                ],
                TimeSpan.FromMinutes(3),
                cancellationToken).ConfigureAwait(false);

            if (installOut.Started && installOut.ExitCode == 0)
            {
                await CheckStatusAsync(cancellationToken).ConfigureAwait(false);
                return new TailscaleInstallResult(
                    IsSuccess: true,
                    LaunchedExternalBrowser: false,
                    Method: "winget",
                    Message: "Tailscale installato con successo tramite Windows Package Manager (winget). Accedi con il tuo account su PC e telefono.");
            }
        }

        bool opened = _runner.OpenDownloadPage(OfficialDownloadUrl);
        return new TailscaleInstallResult(
            IsSuccess: opened,
            LaunchedExternalBrowser: opened,
            Method: opened ? "official_download_page" : "manual_required",
            Message: opened
                ? $"Installazione automatica non completata: ho aperto la pagina ufficiale {OfficialDownloadUrl} per scaricare Tailscale."
                : $"Impossibile avviare l'installazione automatica. Scarica Tailscale manualmente da {OfficialDownloadUrl}.");
    }

    public static bool IsTailscaleCgnatIpv4(IPAddress? address)
    {
        if (address is null)
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        byte[] bytes = address.GetAddressBytes();
        // RFC 6598 / Tailscale CGNAT range: 100.64.0.0/10 (100.64.0.0 - 100.127.255.255)
        return bytes.Length == 4 && bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127;
    }

    public static bool IsTailscaleOrLoopback(IPAddress? address, bool allowLoopback)
    {
        if (address is null)
        {
            return false;
        }

        if (IsTailscaleCgnatIpv4(address))
        {
            return true;
        }

        return allowLoopback && IPAddress.IsLoopback(address);
    }

    public static bool TryParseStatusJson(
        string? json,
        out string backendState,
        out bool selfOnline,
        out string? dnsName) =>
        TryParseStatusJson(json, out backendState, out selfOnline, out dnsName, out _, out _, out _);

    public static bool TryParseStatusJson(
        string? json,
        out string backendState,
        out bool selfOnline,
        out string? dnsName,
        out string? tailscaleIpv4) =>
        TryParseStatusJson(json, out backendState, out selfOnline, out dnsName, out tailscaleIpv4, out _, out _);

    public static bool TryParseStatusJson(
        string? json,
        out string backendState,
        out bool selfOnline,
        out string? dnsName,
        out string? tailscaleIpv4,
        out string? magicDnsSuffix,
        out bool? httpsCertificatesEnabled)
    {
        backendState = "Unknown";
        selfOnline = false;
        dnsName = null;
        tailscaleIpv4 = null;
        magicDnsSuffix = null;
        httpsCertificatesEnabled = null;

        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (doc.RootElement.TryGetProperty("BackendState", out JsonElement stateEl) &&
                stateEl.ValueKind == JsonValueKind.String)
            {
                backendState = stateEl.GetString()?.Trim() ?? "Unknown";
            }

            if (doc.RootElement.TryGetProperty("MagicDNSSuffix", out JsonElement magicEl) &&
                magicEl.ValueKind == JsonValueKind.String)
            {
                string? rawMagic = magicEl.GetString()?.Trim().TrimEnd('.');
                if (!string.IsNullOrWhiteSpace(rawMagic)) magicDnsSuffix = rawMagic;
            }

            if (doc.RootElement.TryGetProperty("CertDomains", out JsonElement certEl) &&
                certEl.ValueKind == JsonValueKind.Array)
            {
                httpsCertificatesEnabled = certEl.GetArrayLength() > 0;
            }

            if (doc.RootElement.TryGetProperty("Self", out JsonElement selfEl) &&
                selfEl.ValueKind == JsonValueKind.Object)
            {
                if (selfEl.TryGetProperty("Online", out JsonElement onlineEl) &&
                    onlineEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    selfOnline = onlineEl.GetBoolean();
                }

                if (selfEl.TryGetProperty("DNSName", out JsonElement dnsEl) &&
                    dnsEl.ValueKind == JsonValueKind.String)
                {
                    string? rawDns = dnsEl.GetString()?.Trim().TrimEnd('.');
                    if (!string.IsNullOrWhiteSpace(rawDns))
                    {
                        dnsName = rawDns;
                    }
                }

                if (selfEl.TryGetProperty("TailscaleIPs", out JsonElement ipsEl) &&
                    ipsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement ipEl in ipsEl.EnumerateArray())
                    {
                        if (ipEl.ValueKind != JsonValueKind.String)
                        {
                            continue;
                        }

                        string? rawIp = ipEl.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(rawIp) &&
                            IPAddress.TryParse(rawIp, out IPAddress? parsedIp) &&
                            IsTailscaleCgnatIpv4(parsedIp))
                        {
                            tailscaleIpv4 = parsedIp.ToString();
                            break;
                        }
                    }
                }
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private TailscaleStatusSnapshot SaveStatus(TailscaleStatusSnapshot status)
    {
        lock (_gate)
        {
            _lastStatus = status;
        }

        return status;
    }
}
