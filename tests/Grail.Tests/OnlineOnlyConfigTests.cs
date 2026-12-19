using System.Net;
using System.Net.Http;
using Grail.Core.Config;
using Grail.Tools.System;

namespace Grail.Tests;

public sealed class OnlineOnlyConfigTests : IDisposable
{
    private readonly string _tempDir;

    public OnlineOnlyConfigTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "grail-online-only-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup lock.
        }
    }

    [Fact]
    public void OnlineEndpointsConfigStore_PersistsNormalizedHttpsOrigins_AndRejectsUnsafeUrls()
    {
        string configPath = Path.Combine(_tempDir, "online_endpoints.json");
        var store = new OnlineEndpointsConfigStore(configPath, _ => null);

        // Default prefill when nothing is saved yet
        Assert.Equal(OnlineEndpointsConfigStore.DefaultOnlineBackendUrl, store.ResolveBackendUrl());
        Assert.Equal(string.Empty, store.ResolveDashboardUrl());

        // Valid HTTPS origins normalize trailing slashes
        store.SaveSettings(new OnlineEndpointsSettings(
            BackendBaseUrl: "https://my-grail.onrender.com/",
            DashboardUrl: "https://my-grail.pages.dev/"));

        Assert.Equal("https://my-grail.onrender.com", store.ResolveBackendUrl());
        Assert.Equal("https://my-grail.pages.dev", store.ResolveDashboardUrl());

        // Preferred override takes precedence if valid HTTPS
        Assert.Equal("https://custom.onrender.com", store.ResolveBackendUrl("https://custom.onrender.com/"));

        // Unsafe URLs are rejected
        Assert.Throws<ArgumentException>(() => store.SaveSettings(new OnlineEndpointsSettings("http://my-grail.onrender.com", "")));
        Assert.Throws<ArgumentException>(() => store.SaveSettings(new OnlineEndpointsSettings("https://127.0.0.1:5080", "")));
        Assert.Throws<ArgumentException>(() => store.SaveSettings(new OnlineEndpointsSettings("", "https://my-grail.pages.dev/?api_key=secret")));
        Assert.Throws<ArgumentException>(() => store.SaveSettings(new OnlineEndpointsSettings("", "https://user:pass@my-grail.pages.dev")));
        Assert.Throws<ArgumentException>(() => store.SaveSettings(new OnlineEndpointsSettings("", "https://my-grail.pages.dev/subpath")));
    }

    [Fact]
    public void OnlineEndpointsConfigStore_UsesEnvFallback_WhenLocalFileIsEmpty()
    {
        string configPath = Path.Combine(_tempDir, "empty_endpoints.json");
        var store = new OnlineEndpointsConfigStore(
            configPath,
            name => name switch
            {
                OnlineEndpointsConfigStore.BackendUrlEnvVar => "https://env-backend.onrender.com/",
                OnlineEndpointsConfigStore.DashboardUrlEnvVar => "https://env-dash.pages.dev/",
                _ => null
            });

        Assert.Equal("https://env-backend.onrender.com", store.ResolveBackendUrl());
        Assert.Equal("https://env-dash.pages.dev", store.ResolveDashboardUrl());
    }

    [Fact]
    public async Task OnlineBackendHealthChecker_ChecksHealthEndpointWithoutSecrets()
    {
        var handler = new StubHttpHandler(HttpStatusCode.OK);
        using var httpClient = new HttpClient(handler);
        var checker = new OnlineBackendHealthChecker(httpClient);

        OnlineBackendHealthResult ok = await checker.CheckHealthAsync("https://grail-backend.onrender.com/");
        Assert.True(ok.IsReachable);
        Assert.Equal(200, ok.HttpStatusCode);
        Assert.Equal("https://grail-backend.onrender.com/health", handler.LastRequestUri?.AbsoluteUri);
        Assert.False(handler.HadAuthHeaders);

        var downHandler = new StubHttpHandler(HttpStatusCode.ServiceUnavailable);
        using var downClient = new HttpClient(downHandler);
        var downChecker = new OnlineBackendHealthChecker(downClient);

        OnlineBackendHealthResult down = await downChecker.CheckHealthAsync("https://grail-backend.onrender.com");
        Assert.False(down.IsReachable);
        Assert.Equal(503, down.HttpStatusCode);
    }

    [Fact]
    public void DashboardLaunchUrlBuilder_PrefillsNonSecretFieldsOnly()
    {
        // Task 63: Apri dashboard compila backend + Tailscale diretto + nome PC.
        string? url = DashboardLaunchUrlBuilder.Build(
            "https://grail-dashboard.example.workers.dev/",
            "https://grail-backend.onrender.com/",
            "mio-pc.tail1234.ts.net",
            null,
            "primary-pc");
        Assert.NotNull(url);
        Assert.StartsWith("https://grail-dashboard.example.workers.dev/#", url, StringComparison.Ordinal);
        Assert.Contains("grail_backend_url=https%3A%2F%2Fgrail-backend.onrender.com", url, StringComparison.Ordinal);
        Assert.Contains("grail_direct_url=https%3A%2F%2Fmio-pc.tail1234.ts.net", url, StringComparison.Ordinal);
        Assert.Contains("grail_device_id=primary-pc", url, StringComparison.Ordinal);
        // Regressione: nessuna chiave/segreto in URL.
        Assert.DoesNotContain("api_key", url, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", url, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("passphrase", url, StringComparison.OrdinalIgnoreCase);

        // Porta alternativa del ponte HTTPS mantenuta; vecchia 18470 normalizzata.
        Assert.Contains(
            "grail_direct_url=https%3A%2F%2Fmio-pc.tail1234.ts.net%3A8443",
            DashboardLaunchUrlBuilder.Build("https://d.pages.dev", null, "https://mio-pc.tail1234.ts.net:8443", null, null)!,
            StringComparison.Ordinal);
        Assert.Contains(
            "grail_direct_url=https%3A%2F%2Fmio-pc.tail1234.ts.net&",
            DashboardLaunchUrlBuilder.Build("https://d.pages.dev", null, "http://mio-pc.tail1234.ts.net:18470", null, "pc")!,
            StringComparison.Ordinal);

        // Ponte non pronto: solo nome MagicDNS, dichiarato lato dashboard.
        string? dnsOnly = DashboardLaunchUrlBuilder.Build(
            "https://d.pages.dev", null, null, "Mio-PC.tail1234.ts.net.", null);
        Assert.Contains("grail_tailscale_dns=mio-pc.tail1234.ts.net", dnsOnly!, StringComparison.Ordinal);
        Assert.DoesNotContain("grail_direct_url", dnsOnly!, StringComparison.Ordinal);

        // Valori non validi/segreti scartati; dashboard non valida -> null.
        Assert.Null(DashboardLaunchUrlBuilder.Build("http://d.pages.dev", null, null, null, null));
        string? cleaned = DashboardLaunchUrlBuilder.Build(
            "https://d.pages.dev",
            "https://backend.example.test/?api_key=segreto",
            "https://evil.example.test",
            "non-un-nome-ts",
            "pc con spazi!");
        Assert.Equal("https://d.pages.dev", cleaned);
    }

    [Fact]
    public void GuidedSetupHelper_EvaluateOnlineDashboardStatus_ReflectsCloudflareConfiguration()
    {
        string configPath = Path.Combine(_tempDir, "dash_status.json");
        var store = new OnlineEndpointsConfigStore(configPath, _ => null);

        FeatureStatusReport missing = GuidedSetupHelper.EvaluateOnlineDashboardStatus(store);
        Assert.Equal(FeatureHealthState.NotConfigured, missing.State);

        store.SaveSettings(new OnlineEndpointsSettings(string.Empty, "https://grail-app.pages.dev"));
        FeatureStatusReport active = GuidedSetupHelper.EvaluateOnlineDashboardStatus(store);
        Assert.Equal(FeatureHealthState.Active, active.State);
        Assert.Contains("https://grail-app.pages.dev", active.DetailedReason, StringComparison.Ordinal);
    }

    [Fact]
    public void WindowsStartupManager_AppBackgroundStartup_RegistersWithBackgroundFlagOnly()
    {
        var registry = new InMemoryStartupRegistry();
        var manager = new WindowsStartupManager(registry);

        bool changed = manager.SetEnabled(true, @"C:\Apps\Grail\Grail.App.exe", startMinimized: true);
        Assert.True(changed);
        Assert.True(manager.IsEnabled());
        Assert.Equal("\"C:\\Apps\\Grail\\Grail.App.exe\" --background", registry.Value);

        Assert.True(manager.SetEnabled(false));
        Assert.False(manager.IsEnabled());
        Assert.Null(registry.Value);
    }

    [Fact]
    public void OnlineOnlyArchitecture_HasNoObsoleteLocalSupervisorOrStartupEmailCode_AndHasOnlineTopbarPills()
    {
        string repoRoot = FindRepoRoot();

        Assert.False(Directory.Exists(Path.Combine(repoRoot, "src", "Grail.Core", "Background")));
        Assert.False(Directory.Exists(Path.Combine(repoRoot, "src", "Grail.Core", "Notifications")));
        Assert.False(Directory.Exists(Path.Combine(repoRoot, "src", "Grail.Tools", "Background")));
        Assert.False(Directory.Exists(Path.Combine(repoRoot, "src", "Grail.Tools", "Notifications")));

        string topbarXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.App", "Views", "TopStatusBarControl.xaml"));
        Assert.Contains("Text=\"App\"", topbarXaml, StringComparison.Ordinal);
        Assert.Contains("Text=\"Backend online\"", topbarXaml, StringComparison.Ordinal);
        Assert.Contains("Text=\"Gemini\"", topbarXaml, StringComparison.Ordinal);
        Assert.Contains("Text=\"Backup GitHub\"", topbarXaml, StringComparison.Ordinal);
        Assert.Contains("Text=\"AGY\"", topbarXaml, StringComparison.Ordinal);
        Assert.Contains("Text=\"Muse\"", topbarXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("FrontendPill", topbarXaml, StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Grail.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Unable to locate Grail repository root.");
    }

    private sealed class StubHttpHandler(HttpStatusCode statusCode) : HttpMessageHandler
    {
        public Uri? LastRequestUri { get; private set; }
        public bool HadAuthHeaders { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequestUri = request.RequestUri;
            HadAuthHeaders = request.Headers.Authorization is not null ||
                             request.Headers.Contains("X-Api-Key");
            return Task.FromResult(new HttpResponseMessage(statusCode));
        }
    }

    private sealed class InMemoryStartupRegistry : IStartupRegistryBackend
    {
        public string? Value { get; private set; }
        public string? GetValue(string name) => Value;
        public void SetValue(string name, string command) => Value = command;
        public void DeleteValue(string name) => Value = null;
    }
}

