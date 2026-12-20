using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Grail.Backend.GeminiLive;
using Grail.Backend.Models;
using Grail.Backend.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Grail.Tests;

/// <summary>
/// Task 65 — Gemini Live in dashboard con token effimero: la chiave vera
/// resta sul backend, il token è usa-e-getta e vincolato, gli errori sono
/// dichiarati col passo da fare. Nessun segreto reale nei test.
/// </summary>
public sealed class Task65GeminiLiveDashboardTests
{
    private const string FakeGeminiKey = "fake-gemini-key-for-tests-not-a-secret";
    private const string TestClientKey = "test-t65-client-key-not-a-secret";
    private const string TestAgentLinkKey = "test-t65-agentlink-key-not-a-secret";

    [Fact]
    public async Task TokenService_MissingServerKey_DeclaresStepAndNeverCallsGoogle()
    {
        var handler = new RecordingHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"name":"auth_tokens/should-not-happen"}""", Encoding.UTF8, "application/json")
            });
        var service = CreateService(handler, new Dictionary<string, string?>());

        GeminiLiveTokenResult result = await service.CreateTokenAsync(CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("gemini_key_missing", result.ErrorCode);
        Assert.Contains("GEMINI_API_KEY", result.ErrorMessage);
        Assert.Contains("chat testuale resta", result.ErrorMessage);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task TokenService_MintsSingleUseConstrainedToken_KeyOnlyInHeader()
    {
        string? capturedBody = null;
        string? capturedApiKeyHeader = null;
        string? capturedUrl = null;
        var handler = new RecordingHandler(request =>
        {
            capturedUrl = request.RequestUri!.ToString();
            capturedApiKeyHeader = request.Headers.TryGetValues("x-goog-api-key", out var values)
                ? string.Join(",", values)
                : null;
            capturedBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"name":"auth_tokens/fake-ephemeral-token"}""", Encoding.UTF8, "application/json")
            };
        });
        var service = CreateService(handler, new Dictionary<string, string?>
        {
            ["GEMINI_API_KEY"] = FakeGeminiKey,
            ["GRAIL_GEMINI_LIVE_MAX_SESSION_MINUTES"] = "10"
        });

        GeminiLiveTokenResult result = await service.CreateTokenAsync(CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("auth_tokens/fake-ephemeral-token", result.Token);
        Assert.Equal(600, result.MaxSessionSeconds);
        Assert.Equal(FakeGeminiKey, capturedApiKeyHeader);
        Assert.DoesNotContain(FakeGeminiKey, capturedUrl);
        Assert.DoesNotContain(FakeGeminiKey, capturedBody);

        using var doc = JsonDocument.Parse(capturedBody!);
        JsonElement root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("uses").GetInt32());
        JsonElement setup = root.GetProperty("bidiGenerateContentSetup");
        Assert.Equal(
            $"models/{GeminiLiveTokenService.DefaultLiveModel}",
            setup.GetProperty("model").GetString());
        Assert.Equal(
            "AUDIO",
            setup.GetProperty("generationConfig").GetProperty("responseModalities")[0].GetString());
        Assert.True(setup.TryGetProperty("inputAudioTranscription", out _));
        Assert.True(setup.TryGetProperty("outputAudioTranscription", out _));

        // Regressione permessi dashboard: senza systemInstruction/tools nella
        // setup vincolata dal token, Google ignora la setup del browser e la
        // voce parte senza strumenti ("non ho i permessi").
        string systemInstruction = setup
            .GetProperty("systemInstruction")
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString()!;
        Assert.Contains("os_open_app/os_close_camera", systemInstruction);
        Assert.Contains("browser_fill_fields", systemInstruction);
        Assert.Contains("Non dire di non avere permessi", systemInstruction);

        JsonElement declarations = setup
            .GetProperty("tools")[0]
            .GetProperty("functionDeclarations");
        string[] toolNames = declarations
            .EnumerateArray()
            .Select(tool => tool.GetProperty("name").GetString()!)
            .ToArray();
        Assert.Contains("os_open_app", toolNames);
        Assert.Contains("os_close_camera", toolNames);
        Assert.Contains("get_screen_context", toolNames);
        Assert.Contains("browser_read_page", toolNames);
        Assert.Contains("browser_fill_fields", toolNames);
        Assert.Contains("browser_navigate", toolNames);
        Assert.Contains("browser_click", toolNames);
        Assert.Contains("browser_tabs", toolNames);
        Assert.Contains("browser_navigate_back", toolNames);
        Assert.Equal(toolNames.Length, toolNames.Distinct().Count());
        // Nessuno strumento Google aggiuntivo iniettato nella sessione.
        Assert.DoesNotContain("codeExecution", capturedBody);
        Assert.DoesNotContain("googleSearch", capturedBody);
        Assert.DoesNotContain("urlContext", capturedBody);

        JsonElement suspend = declarations
            .EnumerateArray()
            .Single(tool => tool.GetProperty("name").GetString() == "suspend_pc");
        string[] suspendActions = suspend
            .GetProperty("parameters")
            .GetProperty("properties")
            .GetProperty("action")
            .GetProperty("enum")
            .EnumerateArray()
            .Select(action => action.GetString()!)
            .ToArray();
        Assert.Equal(new[] { "suspend", "lock" }, suspendActions);

        // Regressione rifiuto token: lo Schema Google nel POST auth_tokens
        // vuole tipi proto maiuscoli e non conosce additionalProperties;
        // con quelli Google risponde 400 e la dashboard incolpava la chiave.
        Assert.DoesNotContain("additionalProperties", capturedBody);
        Assert.DoesNotContain("\"type\":\"object\"", capturedBody);
        Assert.DoesNotContain("\"type\":\"string\"", capturedBody);
        Assert.Contains("\"type\":\"OBJECT\"", capturedBody);
        Assert.Contains("\"type\":\"STRING\"", capturedBody);
    }

    [Fact]
    public async Task TokenService_BadRequest_ShowsGoogleReasonWithKeyRedacted()
    {
        string googleBody = "{\"error\":{\"code\":400,\"message\":\"Invalid JSON payload received. "
            + "Unknown name \\\"additionalProperties\\\"; key " + FakeGeminiKey
            + " token auth_tokens/segreto-da-oscurare\",\"status\":\"INVALID_ARGUMENT\"}}";
        var service = CreateService(
            new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(googleBody, Encoding.UTF8, "application/json")
            }),
            new Dictionary<string, string?> { ["GEMINI_API_KEY"] = FakeGeminiKey });

        GeminiLiveTokenResult result = await service.CreateTokenAsync(CancellationToken.None);

        Assert.Equal("gemini_key_rejected", result.ErrorCode);
        Assert.Contains("INVALID_ARGUMENT", result.ErrorMessage);
        Assert.Contains("additionalProperties", result.ErrorMessage);
        Assert.DoesNotContain(FakeGeminiKey, result.ErrorMessage);
        Assert.DoesNotContain("segreto-da-oscurare", result.ErrorMessage);
    }

    [Fact]
    public async Task TokenService_QuotaAndRejectedKey_AreDeclaredWithoutLeakingGoogleBody()
    {
        var quotaService = CreateService(
            new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("quota detail that must not leak", Encoding.UTF8, "text/plain")
            }),
            new Dictionary<string, string?> { ["GEMINI_API_KEY"] = FakeGeminiKey });
        GeminiLiveTokenResult quota = await quotaService.CreateTokenAsync(CancellationToken.None);
        Assert.Equal("gemini_quota_exhausted", quota.ErrorCode);
        Assert.DoesNotContain("must not leak", quota.ErrorMessage);
        Assert.DoesNotContain(FakeGeminiKey, quota.ErrorMessage);

        var rejectedService = CreateService(
            new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("key detail that must not leak", Encoding.UTF8, "text/plain")
            }),
            new Dictionary<string, string?> { ["GEMINI_API_KEY"] = FakeGeminiKey });
        GeminiLiveTokenResult rejected = await rejectedService.CreateTokenAsync(CancellationToken.None);
        Assert.Equal("gemini_key_rejected", rejected.ErrorCode);
        Assert.DoesNotContain("must not leak", rejected.ErrorMessage);
        Assert.DoesNotContain(FakeGeminiKey, rejected.ErrorMessage);
    }

    [Fact]
    public async Task TokenEndpoint_ClientRoleOnly_AndMissingGeminiKeyIsDeclared()
    {
        using var harness = new BackendHarness();
        using var client = harness.CreateClient();

        // Ruolo agentlink: niente token voce (solo chiave dashboard/client).
        using (var agentReq = new HttpRequestMessage(HttpMethod.Post, "/api/pc2/gemini-live/token"))
        {
            agentReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestAgentLinkKey);
            agentReq.Content = JsonContent.Create(new { });
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(agentReq)).StatusCode);
        }

        // Client senza GEMINI_API_KEY sul backend: motivo dichiarato col passo.
        using var clientReq = new HttpRequestMessage(HttpMethod.Post, "/api/pc2/gemini-live/token");
        clientReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
        clientReq.Content = JsonContent.Create(new { });
        HttpResponseMessage response = await client.SendAsync(clientReq);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        ApiErrorResponse? error = await response.Content.ReadFromJsonAsync<ApiErrorResponse>();
        Assert.NotNull(error);
        Assert.Equal("gemini_key_missing", error.Error);
        Assert.Contains("GEMINI_API_KEY", error.Message);
    }

    private static GeminiLiveTokenService CreateService(
        HttpMessageHandler handler,
        Dictionary<string, string?> settings)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();
        return new GeminiLiveTokenService(new HttpClient(handler), configuration);
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(responder(request));
        }
    }

    private sealed class BackendHarness : IDisposable
    {
        private readonly string _dir = Path.Combine(
            Path.GetTempPath(), "GrailT65Tests_" + Guid.NewGuid().ToString("N"));
        private readonly WebApplicationFactory<BackendApiEntryPoint> _factory;

        public BackendHarness()
        {
            Directory.CreateDirectory(_dir);
            string dbPath = Path.Combine(_dir, "backend-t65.db");
            _factory = new WebApplicationFactory<BackendApiEntryPoint>()
                .WithWebHostBuilder(builder =>
                {
                    builder.UseEnvironment("Development");
                    builder.ConfigureAppConfiguration((_, cfg) =>
                    {
                        cfg.AddInMemoryCollection(new Dictionary<string, string?>
                        {
                            ["GRAIL_BACKEND_DB_PATH"] = dbPath,
                            ["GRAIL_BACKEND_CLIENT_API_KEY"] = TestClientKey,
                            ["GRAIL_BACKEND_AGENTLINK_API_KEY"] = TestAgentLinkKey,
                            ["GRAIL_BACKEND_RATE_LIMIT_PERMITS"] = "200",
                            ["GRAIL_BACKEND_RATE_LIMIT_WINDOW_SECONDS"] = "60",
                            // GEMINI_API_KEY volutamente assente (null esplicito:
                            // un'eventuale variabile reale della macchina di
                            // test non deve far partire una chiamata a Google).
                            ["GEMINI_API_KEY"] = null,
                            ["GRAIL_GEMINI_API_KEY"] = null
                        });
                    });
                });
        }

        public HttpClient CreateClient() => _factory.CreateClient();

        public void Dispose()
        {
            _factory.Dispose();
            try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
        }
    }
}
