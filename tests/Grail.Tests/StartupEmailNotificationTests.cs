using Grail.Core.Notifications;
using Grail.Core.Policy;
using Grail.Core.Storage;
using Grail.Tools.Security;

namespace Grail.Tests;

public sealed class StartupEmailNotificationTests : IDisposable
{
    private readonly string _tempDir;

    public StartupEmailNotificationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "grail-startup-email-tests", Guid.NewGuid().ToString("N"));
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
            // Best-effort cleanup
        }
    }

    [Fact]
    public async Task NotifyOnAppStartup_DisabledByDefault_AndSkippedOnManualOpen()
    {
        var store = new StartupEmailConfigStore(new DpapiByteProtector(), _tempDir, _ => null);
        var transport = new RecordingEmailTransport();
        var service = new StartupEmailNotificationService(store, transport, new KillSwitch());

        // Default settings: Enabled = false -> 0 emails even on Windows autostart.
        StartupEmailSendResult disabledResult = await service.NotifyOnAppStartupAsync(isAutoStartWithWindows: true);
        Assert.False(disabledResult.IsSuccess);
        Assert.Equal(StartupEmailOutcome.SkippedDisabled, disabledResult.Outcome);
        Assert.Empty(transport.SentMessages);

        // Even when enabled and fully configured, manual app open must NOT send startup email.
        store.SaveSettings(CreateValidSettings());
        store.SavePassword("super-secret-app-password-16ch");

        StartupEmailSendResult manualResult = await service.NotifyOnAppStartupAsync(isAutoStartWithWindows: false);
        Assert.False(manualResult.IsSuccess);
        Assert.Equal(StartupEmailOutcome.SkippedNotAutoStart, manualResult.Outcome);
        Assert.Empty(transport.SentMessages);
    }

    [Fact]
    public async Task NotifyOnAppStartup_SendsOncePerBoot_WithMetadataOnlyAudit_AndNoSecretsInBody()
    {
        const string smtpPassword = "test-app-password-secret-xyz";
        string dbPath = Path.Combine(_tempDir, "grail.db");
        var chatStore = new SqliteChatStore(dbPath);
        var configStore = new StartupEmailConfigStore(new DpapiByteProtector(), _tempDir, _ => null);
        configStore.SaveSettings(CreateValidSettings());
        configStore.SavePassword(smtpPassword);

        // Verify password is encrypted in DPAPI (not plaintext in JSON config or DPAPI file).
        string jsonText = File.ReadAllText(configStore.SettingsFilePath);
        Assert.DoesNotContain(smtpPassword, jsonText, StringComparison.Ordinal);
        Assert.True(configStore.HasDpapiPassword());

        var transport = new RecordingEmailTransport();
        string currentBootId = "boot-1001";
        var service = new StartupEmailNotificationService(
            configStore,
            transport,
            new KillSwitch(),
            auditSink: chatStore,
            utcNowProvider: () => new DateTimeOffset(2026, 12, 16, 14, 0, 0, TimeSpan.Zero),
            bootSessionIdProvider: () => currentBootId);

        // 1st boot autostart -> sends email.
        StartupEmailSendResult first = await service.NotifyOnAppStartupAsync(isAutoStartWithWindows: true);
        Assert.True(first.IsSuccess);
        Assert.Equal(StartupEmailOutcome.Sent, first.Outcome);
        Assert.Single(transport.SentMessages);

        var (msg, opts) = transport.SentMessages[0];
        Assert.Equal("lorenzo@example.com", msg.ToEmail);
        Assert.Contains("https://grail-dashboard.pages.dev", msg.BodyText, StringComparison.Ordinal);
        Assert.DoesNotContain(smtpPassword, msg.BodyText, StringComparison.Ordinal);
        Assert.DoesNotContain(smtpPassword, opts.ToString(), StringComparison.Ordinal);

        // 2nd call during the same OS boot -> deduplicated.
        StartupEmailSendResult duplicate = await service.NotifyOnAppStartupAsync(isAutoStartWithWindows: true);
        Assert.False(duplicate.IsSuccess);
        Assert.Equal(StartupEmailOutcome.SkippedAlreadySentForBoot, duplicate.Outcome);
        Assert.Single(transport.SentMessages);

        // New OS boot -> sends again.
        currentBootId = "boot-1002";
        StartupEmailSendResult nextBoot = await service.NotifyOnAppStartupAsync(isAutoStartWithWindows: true);
        Assert.True(nextBoot.IsSuccess);
        Assert.Equal(2, transport.SentMessages.Count);

        // Verify metadata-only SQLite audit (domain + host only, never password or full recipient address).
        var audit = chatStore.GetRecentStartupEmailAuditEntries(10);
        Assert.Equal(2, audit.Count);
        Assert.Equal("windows_boot_autostart", audit[0].TriggerSource);
        Assert.Equal("Sent", audit[0].Outcome);
        Assert.Equal("example.com", audit[0].RecipientDomain);
        Assert.Equal("grail-dashboard.pages.dev", audit[0].DashboardHost);
        Assert.DoesNotContain("lorenzo@", audit[0].RecipientDomain, StringComparison.Ordinal);
        Assert.DoesNotContain(smtpPassword, audit[0].Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NotifyOnAppStartup_RejectsInsecureDashboardUrl_AndRespectsKillSwitch()
    {
        var configStore = new StartupEmailConfigStore(
            new DpapiByteProtector(),
            _tempDir,
            name => name == StartupEmailConfigStore.SmtpPasswordEnvVar ? "env-smtp-secret" : null);
        var transport = new RecordingEmailTransport();
        var killSwitch = new KillSwitch();
        var sharedKillSwitch = new SharedKillSwitchState(Path.Combine(_tempDir, "kill.flag"));
        var service = new StartupEmailNotificationService(
            configStore,
            transport,
            killSwitch,
            sharedKillSwitch: sharedKillSwitch,
            bootSessionIdProvider: () => "boot-2001");

        // Reject HTTP dashboard URL or URL with query parameters (never pass secrets in GET).
        configStore.SaveSettings(CreateValidSettings() with { DashboardUrl = "http://grail-dashboard.pages.dev" });
        var httpRes = await service.NotifyOnAppStartupAsync(isAutoStartWithWindows: true);
        Assert.Equal(StartupEmailOutcome.BlockedInvalidConfig, httpRes.Outcome);

        configStore.SaveSettings(CreateValidSettings() with { DashboardUrl = "https://grail-dashboard.pages.dev/?api_key=leak" });
        var queryRes = await service.NotifyOnAppStartupAsync(isAutoStartWithWindows: true);
        Assert.Equal(StartupEmailOutcome.BlockedInvalidConfig, queryRes.Outcome);

        // Valid config, but Kill Switch engaged -> blocked with 0 sends.
        configStore.SaveSettings(CreateValidSettings());
        sharedKillSwitch.SetEngaged(true);
        var ksRes = await service.NotifyOnAppStartupAsync(isAutoStartWithWindows: true);
        Assert.Equal(StartupEmailOutcome.BlockedKillSwitch, ksRes.Outcome);
        Assert.Empty(transport.SentMessages);
    }

    [Fact]
    public async Task SendTestEmail_RedactsPasswordOnTransportError_AndDoesNotConsumeBootDeduplication()
    {
        const string smtpPassword = "failing-secret-password-999";
        var configStore = new StartupEmailConfigStore(new DpapiByteProtector(), _tempDir, _ => null);
        configStore.SaveSettings(CreateValidSettings());
        configStore.SavePassword(smtpPassword);

        var failingTransport = new RecordingEmailTransport
        {
            ThrowOnSend = new InvalidOperationException($"SMTP auth failed for password={smtpPassword}")
        };
        var service = new StartupEmailNotificationService(
            configStore,
            failingTransport,
            new KillSwitch(),
            bootSessionIdProvider: () => "boot-3001");

        StartupEmailSendResult failed = await service.SendTestEmailAsync();
        Assert.False(failed.IsSuccess);
        Assert.Equal(StartupEmailOutcome.FailedTransport, failed.Outcome);
        Assert.DoesNotContain(smtpPassword, failed.Message, StringComparison.Ordinal);

        // Boot deduplication file must not be written by manual test.
        Assert.Null(configStore.ReadLastNotifiedBootId());
    }

    private static StartupEmailSettings CreateValidSettings() => new(
        Enabled: true,
        RecipientEmail: "lorenzo@example.com",
        DashboardUrl: "https://grail-dashboard.pages.dev",
        SmtpHost: "smtp.gmail.com",
        SmtpPort: 587,
        SmtpUsername: "sender@example.com",
        SenderEmail: "sender@example.com");

    private sealed class RecordingEmailTransport : IStartupEmailTransport
    {
        public List<(StartupEmailMessage Message, SmtpTransportOptions Options)> SentMessages { get; } = [];
        public Exception? ThrowOnSend { get; set; }

        public Task SendAsync(
            StartupEmailMessage message,
            SmtpTransportOptions options,
            CancellationToken cancellationToken = default)
        {
            if (ThrowOnSend is not null)
            {
                throw ThrowOnSend;
            }

            SentMessages.Add((message, options));
            return Task.CompletedTask;
        }
    }
}
