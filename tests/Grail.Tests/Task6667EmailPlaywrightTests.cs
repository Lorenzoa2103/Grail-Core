using System.Text.Json;
using Grail.Core.BrowserCopilot;
using Grail.Core.Config;
using Grail.Core.Integrations;
using Grail.Core.Mcp;
using Grail.Core.Policy;

namespace Grail.Tests;

/// <summary>Task 66/67: no real credentials/tokens, only fakes.</summary>
public sealed class Task6667EmailPlaywrightTests
{
    private sealed class XorProtector : IByteProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(b => (byte)(b ^ 0x5A)).ToArray();
        public byte[] Unprotect(byte[] ciphertext) => Protect(ciphertext);
    }

    private sealed class FakeEmailProvider : IEmailProvider
    {
        public string ProviderName => "fake";
        public bool IsConfigured => true;
        public Task<IntegrationCallResult<IReadOnlyList<EmailMessageSummary>>> ListRecentAsync(
            int limit = 10, CancellationToken cancellationToken = default) =>
            Task.FromResult(new IntegrationCallResult<IReadOnlyList<EmailMessageSummary>>(true,
                [new EmailMessageSummary("1", "Mittente", "Oggetto", DateTimeOffset.UtcNow, true)], "ok"));
    }

    private sealed class FakeCalendarProvider : ICalendarProvider
    {
        public string ProviderName => "fake";
        public bool IsConfigured => true;
        public Task<IntegrationCallResult<IReadOnlyList<CalendarEventSummary>>> ListUpcomingAsync(
            DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default) =>
            Task.FromResult(new IntegrationCallResult<IReadOnlyList<CalendarEventSummary>>(true,
                [new CalendarEventSummary("1", "Evento", fromUtc.AddHours(1), fromUtc.AddHours(2), null)], "ok"));
    }

    [Fact]
    public void EmailErrors_AreSeparatePlainLanguage_NeverGenericException()
    {
        string auth = EmailCalendarDiagnostics.ClassifyEmailError(
            new Exception("[AUTHENTICATIONFAILED] Invalid credentials"), "imap.gmail.com", 993);
        Assert.Contains("password app", auth, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AuthenticationException", auth, StringComparison.Ordinal);

        string appPwd = EmailCalendarDiagnostics.ClassifyEmailError(
            new Exception("Application-specific password required"), "imap.gmail.com", 993);
        Assert.Contains("verifica in due passaggi", appPwd, StringComparison.OrdinalIgnoreCase);

        string imapOff = EmailCalendarDiagnostics.ClassifyEmailError(
            new Exception("IMAP access is disabled"), "imap.gmail.com", 993);
        Assert.Contains("IMAP non è abilitato", imapOff, StringComparison.Ordinal);

        string network = EmailCalendarDiagnostics.ClassifyEmailError(
            new System.Net.Sockets.SocketException(), "imap.gmail.com", 993);
        Assert.Contains("non raggiungibile", network, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("993", network, StringComparison.Ordinal);

        Assert.Equal("abcd1234", EmailCalendarDiagnostics.NormalizeAppPassword("abcd 1234", "imap.gmail.com"));
    }

    [Fact]
    public void CalendarErrors_AreSeparatePlainLanguage()
    {
        Assert.Contains("segreto", EmailCalendarDiagnostics.ClassifyCalendarHttpStatus(403), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("404", EmailCalendarDiagnostics.ClassifyCalendarHttpStatus(404), StringComparison.Ordinal);
        Assert.Contains("temporaneo", EmailCalendarDiagnostics.ClassifyCalendarHttpStatus(503), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("pubblico", EmailCalendarDiagnostics.ClassifyCalendarError(
            new InvalidOperationException("not an ical calendar")), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Status_ShowsSavedSecretsWithoutValues_RemoveOneKeepsOther_TestsSeparate()
    {
        string dir = Path.Combine(Path.GetTempPath(), "grail-task66-" + Guid.NewGuid().ToString("N"));
        var service = new EmailCalendarService(
            new EmailCalendarConfigStore(Path.Combine(dir, "cfg.json")),
            new EmailCalendarSecretStore(new XorProtector(), Path.Combine(dir, "sec.dpapi")),
            new FakeEmailProvider(), new FakeCalendarProvider());
        service.SaveSettings(new EmailCalendarSettings(
            EmailEnabled: true, CalendarEnabled: true,
            ImapHost: "imap.gmail.com", ImapPort: 993, ImapUsername: "utente@example.com"));
        service.SaveSecrets(new EmailCalendarSecrets("password-app-finta", "https://example.com/segreto.ics"));

        EmailCalendarStatus status = service.GetStatus();
        Assert.True(status.HasSavedImapPassword);
        Assert.True(status.HasSavedCalendarIcsUrl);
        Assert.DoesNotContain("password-app-finta", status.EmailMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("segreto.ics", status.CalendarMessage, StringComparison.Ordinal);

        string emailTest = await service.TestEmailAsync();
        Assert.Contains("Prova email riuscita", emailTest, StringComparison.Ordinal);
        Assert.Contains("1 non lette", emailTest, StringComparison.Ordinal);
        string calendarTest = await service.TestCalendarAsync();
        Assert.Contains("Prova calendario riuscita", calendarTest, StringComparison.Ordinal);
        Assert.Contains("Evento", calendarTest, StringComparison.Ordinal);

        service.RemoveImapPassword();
        Assert.False(service.GetStatus().HasSavedImapPassword);
        Assert.True(service.GetStatus().HasSavedCalendarIcsUrl);
        service.RemoveCalendarIcsUrl();
        Assert.False(service.GetStatus().HasSavedCalendarIcsUrl);
    }

    [Fact]
    public void PlaywrightTokenStore_RoundTripsProtected_AcceptsWholeEnvLine()
    {
        string dir = Path.Combine(Path.GetTempPath(), "grail-task67-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "token.dpapi");
        var store = new PlaywrightExtensionTokenStore(new XorProtector(), path);
        Assert.False(store.HasToken);
        store.Save("PLAYWRIGHT_MCP_EXTENSION_TOKEN=token-finto-di-prova-123456");
        Assert.True(store.HasToken);
        Assert.Equal("token-finto-di-prova-123456", store.Load());
        Assert.DoesNotContain("token-finto-di-prova", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.False(PlaywrightExtensionTokenStore.TryNormalize("corto", out _, out string? error));
        Assert.Contains("mai in chat", error!, StringComparison.OrdinalIgnoreCase);
        store.Clear();
        Assert.False(store.HasToken);
    }

    [Fact]
    public void PlaywrightErrors_AreSeparatePlainLanguage()
    {
        Assert.Contains("non installata", PlaywrightConnectionDiagnostics.Classify(
            "Playwright extension not found", extensionInstalled: false, hasSavedToken: false), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Chrome", PlaywrightConnectionDiagnostics.Classify(
            "extension not found", extensionInstalled: true, hasSavedToken: true), StringComparison.Ordinal);
        Assert.Contains("altro profilo", PlaywrightConnectionDiagnostics.Classify(
            "unauthorized: invalid token", extensionInstalled: true, hasSavedToken: true), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Token estensione mancante", PlaywrightConnectionDiagnostics.Classify(
            "token required", extensionInstalled: true, hasSavedToken: false), StringComparison.Ordinal);
        Assert.Contains("non si è avviato", PlaywrightConnectionDiagnostics.Classify(
            "handshake timed out", extensionInstalled: true, hasSavedToken: true), StringComparison.OrdinalIgnoreCase);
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

    private sealed class FakeTransport : IMcpClientTransport
    {
        private readonly Queue<string> _outbox = new();
        private readonly SemaphoreSlim _signal = new(0);
        public bool IsConnected { get; private set; } = true;
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SendLineAsync(string jsonLine, CancellationToken cancellationToken = default)
        {
            using JsonDocument doc = JsonDocument.Parse(jsonLine);
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("id", out JsonElement idEl) || idEl.ValueKind != JsonValueKind.Number)
                return Task.CompletedTask;
            string method = root.GetProperty("method").GetString() ?? string.Empty;
            object result = method == "tools/list"
                ? new { tools = new object[] { new { name = "browser_tabs", description = "tabs", inputSchema = new { type = "object", properties = new { } } } } }
                : new { protocolVersion = McpClientDefaults.ProtocolVersion, capabilities = new { } };
            _outbox.Enqueue(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = idEl.GetInt32(), result }));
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

    [Fact]
    public async Task Connect_AsksTokenOnce_ThenReusesSavedTokenViaChildEnvironmentOnly()
    {
        string dir = Path.Combine(Path.GetTempPath(), "grail-task67-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var ks = new KillSwitch();
        var validations = new List<McpCommandValidationResult>();
        string mcpConfigPath = Path.Combine(dir, "mcp.json");
        await using var mcp = new McpClientService(new McpClientConfigStore(mcpConfigPath), ks,
            transportFactory: v => { validations.Add(v); return new FakeTransport(); });
        var tokenStore = new PlaywrightExtensionTokenStore(new XorProtector(), Path.Combine(dir, "token.dpapi"));
        using var service = new BrowserCopilotService(
            new BrowserCopilotConfigStore(Path.Combine(dir, "bc.json")), mcp, new StubProbe(),
            new PolicyEngine(ks), ks, extensionTokenStore: tokenStore);

        // First connect without token: dedicated outcome, nothing started.
        BrowserActionResult missing = await service.ConnectAsync();
        Assert.False(missing.IsSuccess);
        Assert.Equal(BrowserCopilotOutcome.MissingExtensionToken, missing.Outcome);
        Assert.Empty(validations);
        Assert.False(service.GetStatusSnapshot().HasSavedExtensionToken);

        // Save once, connect: token only in child environment, never arguments/config.
        Assert.True(service.SaveExtensionToken("token-finto-di-prova-123456").IsSuccess);
        BrowserActionResult first = await service.ConnectAsync();
        Assert.True(first.IsSuccess, first.Message);
        McpCommandValidationResult validation = Assert.Single(validations);
        Assert.Equal("token-finto-di-prova-123456",
            validation.SafeEnvironmentVariables[BrowserCopilotDefaults.OfficialExtensionTokenEnvVar]);
        Assert.DoesNotContain(validation.Arguments, a => a.Contains("token-finto", StringComparison.Ordinal));
        Assert.DoesNotContain("token-finto", File.ReadAllText(mcpConfigPath), StringComparison.Ordinal);
        Assert.True(service.GetStatusSnapshot().HasSavedExtensionToken);
        await service.DisconnectAsync();

        // Second connect (new service = Grail restart) reuses saved token, no re-ask.
        using var restarted = new BrowserCopilotService(
            new BrowserCopilotConfigStore(Path.Combine(dir, "bc.json")), mcp, new StubProbe(),
            new PolicyEngine(ks), ks, extensionTokenStore: tokenStore);
        BrowserActionResult second = await restarted.ConnectAsync();
        Assert.True(second.IsSuccess, second.Message);
        Assert.Equal(2, validations.Count);
        Assert.Equal("token-finto-di-prova-123456",
            validations[1].SafeEnvironmentVariables[BrowserCopilotDefaults.OfficialExtensionTokenEnvVar]);
        await restarted.DisconnectAsync();

        // Remove: next connect asks again.
        Assert.True(restarted.RemoveExtensionToken().IsSuccess);
        BrowserActionResult afterRemove = await restarted.ConnectAsync();
        Assert.Equal(BrowserCopilotOutcome.MissingExtensionToken, afterRemove.Outcome);
    }
}
