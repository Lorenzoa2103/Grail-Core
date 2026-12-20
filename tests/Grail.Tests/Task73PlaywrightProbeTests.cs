using System.Collections.Concurrent;
using System.Text.Json;
using Grail.Core.BrowserCopilot;
using Grail.Core.Config;
using Grail.Core.Mcp;
using Grail.Core.Policy;

namespace Grail.Tests;

/// <summary>
/// Task 73: handshake MCP riuscito non basta a dire "connesso" — serve la
/// prova live browser_tabs verso l'estensione. Nessun token reale: solo finti.
/// </summary>
public sealed class Task73PlaywrightProbeTests
{
    private sealed class XorProtector : IByteProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(b => (byte)(b ^ 0x5A)).ToArray();
        public byte[] Unprotect(byte[] ciphertext) => Protect(ciphertext);
    }

    private sealed class StubProbe : IBrowserCopilotEnvironmentProbe
    {
        public BrowserEnvironmentStatus InspectEnvironment(string? authorizedDownloadFolder = null, string? profileDirName = null) =>
            new(NodeInstalled: true, NodeExecutablePath: @"C:\nodejs\node.exe", NodeVersion: "v22",
                NpmCliScriptPath: null, NpxCliScriptPath: null,
                PlaywrightMcpInstalled: true, PlaywrightMcpCliPath: @"C:\mcp\cli.js", PlaywrightMcpVersion: "0.0.87",
                ExtensionInstalled: true, DetectedBrowsers: ["Google Chrome"],
                ReadinessState: BrowserCopilotReadinessState.ReadyToConnect,
                HonestStatusSummary: "Pronto.", ExactMcpCommandPreview: "node cli.js --extension");
        public Task<BrowserInstallResult> InstallPlaywrightMcpAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BrowserInstallResult(true, "0.0.87", @"C:\mcp\cli.js", "ok"));
        public bool TryOpenOfficialExtensionStore(out string message) { message = "ok"; return true; }
        public bool TryOpenOfficialNodeDownload(out string message) { message = "ok"; return true; }
    }

    /// <summary>Stato condiviso del browser finto: estensione che risponde o no.</summary>
    private sealed class FakeBrowserState
    {
        public bool ExtensionResponds = true;
        public string TabsError = "Playwright extension not found";
        public int TabsCalls;
    }

    private sealed class FakeTransport(FakeBrowserState state) : IMcpClientTransport
    {
        private readonly ConcurrentQueue<string> _outbox = new();
        private readonly SemaphoreSlim _signal = new(0);
        public bool IsConnected { get; private set; } = true;
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SendLineAsync(string jsonLine, CancellationToken cancellationToken = default)
        {
            using JsonDocument doc = JsonDocument.Parse(jsonLine);
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("id", out JsonElement idEl) || idEl.ValueKind != JsonValueKind.Number)
                return Task.CompletedTask;
            int id = idEl.GetInt32();
            string method = root.GetProperty("method").GetString() ?? string.Empty;

            object result;
            if (method == "tools/list")
            {
                result = new
                {
                    tools = new object[]
                    {
                        new { name = "browser_tabs", description = "tabs", inputSchema = new { type = "object", properties = new { } } },
                        new { name = "browser_snapshot", description = "snapshot", inputSchema = new { type = "object", properties = new { } } }
                    }
                };
            }
            else if (method == "tools/call")
            {
                string name = root.GetProperty("params").GetProperty("name").GetString() ?? string.Empty;
                if (name == "browser_tabs")
                {
                    state.TabsCalls++;
                    result = state.ExtensionResponds
                        ? new { content = new[] { new { type = "text", text = "- 0: (current) [Esempio](https://example.com/)" } }, isError = false }
                        : new { content = new[] { new { type = "text", text = state.TabsError } }, isError = true };
                }
                else
                {
                    result = new
                    {
                        content = new[]
                        {
                            new
                            {
                                type = "text",
                                text = "- Page URL: https://example.com/\n- Page Title: Esempio\n- textbox \"Nome\" [ref=e1]"
                            }
                        },
                        isError = false
                    };
                }
            }
            else
            {
                result = new { protocolVersion = McpClientDefaults.ProtocolVersion, capabilities = new { } };
            }

            _outbox.Enqueue(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result }));
            _signal.Release();
            return Task.CompletedTask;
        }

        public async Task<string?> ReadLineAsync(CancellationToken cancellationToken = default)
        {
            await _signal.WaitAsync(cancellationToken).ConfigureAwait(false);
            return _outbox.TryDequeue(out string? line) ? line : null;
        }

        public ValueTask DisposeAsync() { IsConnected = false; return ValueTask.CompletedTask; }
    }

    private sealed record Harness(
        BrowserCopilotService Service, McpClientService Mcp, FakeBrowserState State, string Dir)
        : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Service.Dispose();
            await Mcp.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static Harness CreateHarness()
    {
        string dir = Path.Combine(Path.GetTempPath(), "grail-task73-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var ks = new KillSwitch();
        var state = new FakeBrowserState();
        var mcp = new McpClientService(new McpClientConfigStore(Path.Combine(dir, "mcp.json")), ks,
            transportFactory: _ => new FakeTransport(state));
        var tokenStore = new PlaywrightExtensionTokenStore(new XorProtector(), Path.Combine(dir, "token.dpapi"));
        var service = new BrowserCopilotService(
            new BrowserCopilotConfigStore(Path.Combine(dir, "bc.json")), mcp, new StubProbe(),
            new PolicyEngine(ks), ks, extensionTokenStore: tokenStore);
        Assert.True(service.SaveExtensionToken("token-finto-di-prova-123456").IsSuccess);
        return new Harness(service, mcp, state, dir);
    }

    [Fact]
    public async Task Connect_HandshakeOkButExtensionSilent_NeverSaysConnected()
    {
        await using Harness h = CreateHarness();
        h.State.ExtensionResponds = false;

        BrowserActionResult res = await h.Service.ConnectAsync();

        Assert.False(res.IsSuccess);
        Assert.False(h.Service.IsConnected);
        Assert.False(h.Service.GetStatusSnapshot().ExtensionVerified);
        Assert.Equal(BrowserCopilotConnectionState.Error, h.Service.GetStatusSnapshot().ConnectionState);
        // Punto esatto di rottura + causa distinta, non generico.
        Assert.Contains("browser_tabs", res.Message, StringComparison.Ordinal);
        Assert.Contains("altro profilo", res.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(h.State.TabsCalls >= 1, "la prova live browser_tabs deve essere stata tentata");
    }

    [Fact]
    public async Task Connect_ExtensionResponds_VerifiedConnectedWithGrantedTabs()
    {
        await using Harness h = CreateHarness();

        BrowserActionResult res = await h.Service.ConnectAsync();

        Assert.True(res.IsSuccess, res.Message);
        Assert.True(h.Service.IsConnected);
        Assert.True(h.Service.GetStatusSnapshot().ExtensionVerified);
        Assert.Contains("verificat", res.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1 schede concesse", res.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadPage_AfterChromeReturns_ReconnectsAloneWithoutTokenReentry()
    {
        await using Harness h = CreateHarness();

        // Primo collegamento riuscito: configurazione salvata (Enabled).
        Assert.True((await h.Service.ConnectAsync()).IsSuccess);
        await h.Service.DisconnectAsync();

        // Chrome chiuso/profilo sbagliato all'avvio: autoconnect fallisce onesto.
        h.State.ExtensionResponds = false;
        BrowserActionResult auto = await h.Service.AutoConnectIfConfiguredAsync();
        Assert.False(auto.IsSuccess);
        Assert.False(h.Service.IsConnected);

        // Comando con Chrome ancora non pronto: causa distinta, niente falso ok.
        BrowserActionResult failedRead = await h.Service.ReadActivePageAsync();
        Assert.False(failedRead.IsSuccess);
        Assert.Contains("altro profilo", failedRead.Message, StringComparison.OrdinalIgnoreCase);

        // Chrome col profilo giusto riaperto: "leggi pagina" si ricollega da
        // solo (token salvato riusato) e legge davvero la struttura.
        h.State.ExtensionResponds = true;
        BrowserActionResult read = await h.Service.ReadActivePageAsync();
        Assert.True(read.IsSuccess, read.Message);
        Assert.True(h.Service.IsConnected);
        Assert.NotNull(read.Snapshot);
    }

    [Fact]
    public void Diagnostics_DistinctFailureKinds_AndPageErrorsAreNotConnectionFailures()
    {
        Assert.Equal(PlaywrightConnectionFailureKind.ExtensionNotResponding,
            PlaywrightConnectionDiagnostics.ClassifyKind("extension not found", true, true));
        Assert.Equal(PlaywrightConnectionFailureKind.ExtensionNotInstalled,
            PlaywrightConnectionDiagnostics.ClassifyKind("extension not found", false, false));
        Assert.Equal(PlaywrightConnectionFailureKind.TokenRejected,
            PlaywrightConnectionDiagnostics.ClassifyKind("unauthorized: invalid token", true, true));
        Assert.Equal(PlaywrightConnectionFailureKind.TokenMissing,
            PlaywrightConnectionDiagnostics.ClassifyKind("token required", true, false));
        Assert.Equal(PlaywrightConnectionFailureKind.NoTabGranted,
            PlaywrightConnectionDiagnostics.ClassifyKind("waiting for approval: select a tab", true, true));
        Assert.Equal(PlaywrightConnectionFailureKind.ChromeClosedOrWrongProfile,
            PlaywrightConnectionDiagnostics.ClassifyKind("browser closed", true, true));
        Assert.Equal(PlaywrightConnectionFailureKind.ExtensionTimeout,
            PlaywrightConnectionDiagnostics.ClassifyKind("timed out waiting for extension", true, true));

        Assert.Contains("nessuna scheda concessa",
            PlaywrightConnectionDiagnostics.Classify("no tab granted", true, true),
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Timeout in attesa dell'estensione",
            PlaywrightConnectionDiagnostics.Classify("extension connect timed out", true, true),
            StringComparison.Ordinal);

        // Timeout di navigazione = errore pagina, non guasto collegamento.
        Assert.False(PlaywrightConnectionDiagnostics.IsConnectionFailure(
            "Timeout 30000ms exceeded while navigating to https://example.com"));
        Assert.True(PlaywrightConnectionDiagnostics.IsConnectionFailure(
            "Timed out waiting for extension connection"));
    }

    [Fact]
    public void GenericPlaywrightPreset_LeftExactlyWhereItWas()
    {
        McpServerPreset preset = Assert.Single(McpPresetCatalog.All,
            p => p.Id == BrowserCopilotDefaults.ServerId);
        Assert.Equal("npx", preset.Command);
        Assert.Equal(["-y", "@playwright/mcp@latest", "--extension"], preset.Arguments);
    }
}
