using Grail.Core.Config;
using Grail.Core.DelegatedWorker;
using Grail.Core.Integrations;
using Grail.Tools.Integrations;

namespace Grail.Tests;

public sealed class Task58EmailCalendarTests
{
    private sealed class XorProtector : IByteProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(b => (byte)(b ^ 0x5A)).ToArray();
        public byte[] Unprotect(byte[] ciphertext) => Protect(ciphertext);
    }

    [Fact]
    public void Guards_AcceptRealImapAndHttpsIcs_RejectLocalAndPlainHttp()
    {
        Assert.True(EmailCalendarGuards.TryValidateImap("imap.gmail.com", 993, "utente@example.com", out _));
        Assert.False(EmailCalendarGuards.TryValidateImap("https://imap.gmail.com", 993, "utente@example.com", out _));
        Assert.True(EmailCalendarGuards.TryValidateCalendarIcsUrl(
            "webcal://calendar.google.com/calendar/ical/segreto/basic.ics", out Uri? uri, out _));
        Assert.Equal("https", uri!.Scheme);
        Assert.False(EmailCalendarGuards.TryValidateCalendarIcsUrl("http://example.com/cal.ics", out _, out _));
        Assert.False(EmailCalendarGuards.TryValidateCalendarIcsUrl("https://localhost/cal.ics", out _, out _));
        Assert.False(EmailCalendarGuards.TryValidateCalendarIcsUrl("https://192.168.1.2/cal.ics", out _, out _));
    }

    [Fact]
    public void SecretStore_RoundTripsWithoutPlaintextOnDisk()
    {
        string dir = Path.Combine(Path.GetTempPath(), "grail-task58-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "secrets.dpapi");
        var store = new EmailCalendarSecretStore(new XorProtector(), path);
        store.Save(new EmailCalendarSecrets("password-app-segreta", "https://example.com/privato.ics"));
        Assert.Equal("password-app-segreta", store.Load().ImapPassword);
        string onDisk = File.ReadAllText(path);
        Assert.DoesNotContain("password-app-segreta", onDisk, StringComparison.Ordinal);
        Assert.DoesNotContain("privato.ics", onDisk, StringComparison.Ordinal);
        store.Clear();
        Assert.False(store.Load().HasImapPassword);
    }

    [Fact]
    public async Task Service_HonestWhenNotConfigured_AndBriefingSections()
    {
        string dir = Path.Combine(Path.GetTempPath(), "grail-task58-" + Guid.NewGuid().ToString("N"));
        var service = new EmailCalendarService(
            new EmailCalendarConfigStore(Path.Combine(dir, "cfg.json")),
            new EmailCalendarSecretStore(new XorProtector(), Path.Combine(dir, "sec.dpapi")),
            new NullEmailProvider(), new NullCalendarProvider());
        Assert.False(service.GetStatus().EmailConfigured);
        var sections = await service.BuildBriefingSectionsAsync();
        Assert.Equal(2, sections.Count);
        Assert.Contains(sections, s => s.Contains("Calendario", StringComparison.Ordinal));
        Assert.Contains(sections, s => s.Contains("Email", StringComparison.Ordinal));
    }

    [Fact]
    public void IcalParser_ReadsEventAndRecurrence()
    {
        string ics = string.Join("\r\n",
            "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//Grail//Test//IT",
            "BEGIN:VEVENT", "UID:evento-1", "DTSTAMP:20261218T080000Z",
            "DTSTART:20261219T090000Z", "DTEND:20261219T100000Z",
            "RRULE:FREQ=DAILY;COUNT=3", "SUMMARY:Riunione", "LOCATION:Sala 1", "END:VEVENT",
            "END:VCALENDAR");
        var events = IcalCalendarProvider.ParseUpcoming(
            ics, new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(3, events.Count);
        Assert.All(events, e => Assert.Equal("Riunione", e.Title));
    }

    [Fact]
    public void Catalog_IntegrationsReal_ChecklistDeveloperOnly()
    {
        SettingsNavigationItem integrations = SettingsNavigationCatalog.FindByKey("integrations");
        Assert.False(integrations.IsAdvanced);
        Assert.DoesNotContain("future", integrations.Description, StringComparison.OrdinalIgnoreCase);
        SettingsNavigationItem checklist = SettingsNavigationCatalog.FindByKey("checklist");
        Assert.True(checklist.IsAdvanced);
        Assert.Equal("Accedi agli strumenti sviluppatore", checklist.Title);
    }

    [Fact]
    public void GuidedN8nExamples_ReadyToAdd()
    {
        var examples = DelegatedWorkerGuards.GetGuidedExamples();
        Assert.True(examples.Count >= 8);
        Assert.Contains(examples, e => e.Id == "esempio-briefing-mattino");
        Assert.Contains(examples, e => e.Id == "esempio-calendario-domani");
        Assert.Equal(examples.Count, examples.Select(e => e.Id).Distinct().Count());
        Assert.Equal(examples.Count, examples.Select(e => e.DefaultN8nWebhookPath).Distinct().Count());
    }
}
