using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Grail.Tools.Vision;

/// <summary>
/// Installazione automatica di agent-desktop (Vercel Labs, Apache-2.0, repo
/// 1000+ stelle): se il binario incluso manca accanto a Grail, al primo avvio
/// (o dal pulsante Installa in Dipendenze) Grail lo scarica da solo dalla
/// release GitHub ufficiale, verifica lo SHA256 contro checksums.txt e lo
/// prepara in agent-desktop/agent-desktop.exe accanto all'eseguibile.
/// Nessun account, nessun Node/npm, nessun passo manuale. Binario upstream
/// non firmato: Smart App Control su Windows pulito può bloccarlo; l'errore
/// viene dichiarato, senza ripiegare su immagini.
/// </summary>
public static class AgentDesktopInstaller
{
    public const string Version = "1.4.1";

    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Grail", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static bool IsInstalled(string? baseDirectory = null) =>
        new AgentDesktopClient(baseDirectory: baseDirectory).ResolveBinaryPath() is not null;

    /// <summary>Scarica e prepara agent-desktop se assente. Idempotente.</summary>
    public static async Task<(bool Ok, string Message)> EnsureInstalledAsync(
        string? baseDirectory = null,
        CancellationToken cancellationToken = default)
    {
        string baseDir = baseDirectory ?? AppContext.BaseDirectory;
        if (IsInstalled(baseDir))
        {
            return (true, "agent-desktop già presente accanto a Grail.");
        }

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsInstalled(baseDir))
            {
                return (true, "agent-desktop già presente accanto a Grail.");
            }

            string arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "aarch64" : "x86_64";
            string releaseUrl = $"https://api.github.com/repos/vercel-labs/agent-desktop/releases/tags/v{Version}";
            using JsonDocument release = JsonDocument.Parse(
                await Http.GetStringAsync(releaseUrl, cancellationToken).ConfigureAwait(false));

            string? assetName = null;
            string? assetUrl = null;
            string? checksumsUrl = null;
            foreach (JsonElement asset in release.RootElement.GetProperty("assets").EnumerateArray())
            {
                string name = asset.GetProperty("name").GetString() ?? string.Empty;
                string url = asset.GetProperty("browser_download_url").GetString() ?? string.Empty;
                if (name.Equals("checksums.txt", StringComparison.OrdinalIgnoreCase))
                {
                    checksumsUrl = url;
                }
                else if (name.Contains("windows", StringComparison.OrdinalIgnoreCase)
                         && name.Contains(arch, StringComparison.OrdinalIgnoreCase)
                         && name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)
                         && !name.Contains("ffi", StringComparison.OrdinalIgnoreCase))
                {
                    assetName = name;
                    assetUrl = url;
                }
            }

            if (assetName is null || assetUrl is null)
            {
                return (false, $"Nessun archivio Windows {arch} nella release v{Version} di agent-desktop.");
            }

            string tmp = Path.Combine(Path.GetTempPath(), $"agent-desktop-{Version}-{arch}");
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }

            Directory.CreateDirectory(tmp);
            try
            {
                string archive = Path.Combine(tmp, assetName);
                await DownloadAsync(assetUrl, archive, cancellationToken).ConfigureAwait(false);

                if (checksumsUrl is not null)
                {
                    string sums = await Http.GetStringAsync(checksumsUrl, cancellationToken).ConfigureAwait(false);
                    string? expected = sums.Split('\n')
                        .Select(line => line.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                        .Where(parts => parts.Length >= 2 && parts[1].TrimStart('*').EndsWith(assetName, StringComparison.OrdinalIgnoreCase))
                        .Select(parts => parts[0])
                        .FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(expected))
                    {
                        string actual = Convert.ToHexString(
                            SHA256.HashData(await File.ReadAllBytesAsync(archive, cancellationToken).ConfigureAwait(false)))
                            .ToLowerInvariant();
                        if (!actual.Equals(expected.Trim().ToLowerInvariant(), StringComparison.Ordinal))
                        {
                            return (false, "SHA256 di agent-desktop non combacia con checksums.txt: download scartato.");
                        }
                    }
                }

                string extractDir = Path.Combine(tmp, "extract");
                Directory.CreateDirectory(extractDir);
                if (!await ExtractTarGzAsync(archive, extractDir, cancellationToken).ConfigureAwait(false))
                {
                    return (false, "Estrazione di agent-desktop non riuscita (tar.exe di Windows non disponibile o archivio non valido).");
                }

                string? exe = Directory.EnumerateFiles(extractDir, AgentDesktopClient.BinaryFileName, SearchOption.AllDirectories)
                    .FirstOrDefault();
                if (exe is null)
                {
                    return (false, $"agent-desktop.exe non trovato in {assetName}.");
                }

                string outputDir = Path.Combine(baseDir, "agent-desktop");
                Directory.CreateDirectory(outputDir);
                File.Copy(exe, Path.Combine(outputDir, AgentDesktopClient.BinaryFileName), overwrite: true);
                string? license = Directory.EnumerateFiles(extractDir, "LICENSE*", SearchOption.AllDirectories).FirstOrDefault();
                if (license is not null)
                {
                    File.Copy(license, Path.Combine(outputDir, "LICENSE-agent-desktop.txt"), overwrite: true);
                }

                await File.WriteAllTextAsync(
                    Path.Combine(outputDir, "AGENT-DESKTOP.txt"),
                    $"agent-desktop v{Version} ({arch}) - vercel-labs/agent-desktop - Apache-2.0 - binario non firmato",
                    cancellationToken).ConfigureAwait(false);

                return (true, $"agent-desktop v{Version} scaricato e pronto accanto a Grail.");
            }
            finally
            {
                try { Directory.Delete(tmp, recursive: true); } catch { /* pulizia best-effort */ }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (false, $"Download agent-desktop non riuscito: {ex.Message}");
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task DownloadAsync(string url, string destination, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await Http.GetAsync(
            url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using FileStream target = File.Create(destination);
        await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> ExtractTarGzAsync(string archive, string extractDir, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "tar.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("-xzf");
        startInfo.ArgumentList.Add(archive);
        startInfo.ArgumentList.Add("-C");
        startInfo.ArgumentList.Add(extractDir);

        try
        {
            using Process process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("tar.exe non avviato.");
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }
}
