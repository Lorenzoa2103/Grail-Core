using System.Net;
using System.Text;
using Grail.Core.Agent;
using Grail.Core.Brain;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.Gemini;
using Grail.Core.Skills;
using Grail.Core.Storage;
using Grail.Tools.Security;

namespace Grail.Tests;

/// <summary>
/// Task 74 (hold-to-confirm «Verifica ultimo report») e Task 77 (menu slash
/// leggibile + istruzioni skill complete nel prompt da slash, anche emergency quota).
/// </summary>
public sealed class Task7477HoldSlashSkillTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "grail-7477-" + Guid.NewGuid().ToString("N"));

    public Task7477HoldSlashSkillTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* temp cleanup */ }
    }

    [Fact]
    public void Task74_VerifyButton_IsHoldToConfirmOnlyThere_ReleaseCancels_CompleteFiresOnce()
    {
        string root = FindRepoRoot();
        string xaml = Read(root, "src/Grail.App/Views/GitHubSyncSectionView.xaml");
        string code = Read(root, "src/Grail.App/Views/GitHubSyncSectionView.xaml.cs");
        string control = Read(root, "src/Grail.App/Controls/HoldToConfirmButton.cs");
        string theme = Read(root, "src/Grail.App/Themes/GrailFluentTheme.xaml");

        // Pulsante ripristinato come pre-Task 71: hold 1s + animazione, niente Click diretto.
        Assert.Contains("controls:HoldToConfirmButton x:Name=\"RestoreVerifyButton\"", xaml, StringComparison.Ordinal);
        Assert.Contains("HoldDuration=\"0:0:1\"", xaml, StringComparison.Ordinal);
        Assert.Contains("HoldConfirmed=\"RestoreVerify_Click\"", xaml, StringComparison.Ordinal);
        Assert.Contains("tieni premuto 1s", xaml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("rilasciandolo prima annulli", xaml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("decifra solo in memoria", xaml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("non scrive il report in chiaro su disco", xaml, StringComparison.OrdinalIgnoreCase);

        // Rilascio prima / perdita capture / tasto rilasciato: annulla senza eseguire.
        Assert.Contains("OnPreviewMouseLeftButtonUp", control, StringComparison.Ordinal);
        Assert.Contains("OnLostMouseCapture", control, StringComparison.Ordinal);
        Assert.Contains("CancelHold();", control, StringComparison.Ordinal);
        // Clic standard soppresso: parte solo a hold completato, una volta sola.
        Assert.Contains("protected override void OnClick()", control, StringComparison.Ordinal);
        Assert.Contains("_triggeredDuringCurrentHold", control, StringComparison.Ordinal);
        Assert.Contains("RaiseEvent(new RoutedEventArgs(HoldConfirmedEvent, this))", control, StringComparison.Ordinal);
        // Animazione avanzamento visibile.
        Assert.Contains("PART_ProgressScale", control, StringComparison.Ordinal);
        Assert.Contains("PART_ProgressScale", theme, StringComparison.Ordinal);
        Assert.Contains("IsHolding", theme, StringComparison.Ordinal);

        // Niente doppio avvio e esito dichiarato se backup non configurato.
        Assert.Contains("_restoreVerifyRunning", code, StringComparison.Ordinal);
        Assert.Contains("backup GitHub non configurato", code, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("RestoreAndVerifyLatestAsync", code, StringComparison.Ordinal);

        // Hold resta solo su questo pulsante: nessun'altra vista lo usa.
        string[] views = Directory.GetFiles(Path.Combine(root, "src", "Grail.App", "Views"), "*.xaml");
        foreach (string view in views.Where(v => !v.EndsWith("GitHubSyncSectionView.xaml", StringComparison.Ordinal)))
        {
            Assert.DoesNotContain("HoldToConfirmButton", File.ReadAllText(view), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Task77_SlashMenu_OpaqueHighContrast_SelectedEvident_BothThemes_ChatAndWidget()
    {
        string root = FindRepoRoot();
        string chat = Read(root, "src/Grail.App/Views/ChatSectionView.xaml");
        string widget = Read(root, "src/Grail.App/Views/FloatingWidgetWindow.xaml");
        string theme = Read(root, "src/Grail.App/Themes/GrailFluentTheme.xaml");
        string app = Read(root, "src/Grail.App/App.xaml.cs");

        foreach (string xaml in new[] { chat, widget })
        {
            Assert.Contains("GrailSlashMenuBackgroundBrush", xaml, StringComparison.Ordinal);
            Assert.Contains("GrailSlashMenuBorderBrush", xaml, StringComparison.Ordinal);
            Assert.Contains("GrailSlashMenuAccentTextBrush", xaml, StringComparison.Ordinal);
            Assert.Contains("GrailSlashMenuSecondaryTextBrush", xaml, StringComparison.Ordinal);
            Assert.Contains("GrailSlashMenuCategoryBrush", xaml, StringComparison.Ordinal);
            Assert.Contains("ItemContainerStyle=\"{StaticResource GrailSlashMenuItemStyle}\"", xaml, StringComparison.Ordinal);
            // Testo lungo a capo, non troncato/nascosto nel menu.
            Assert.DoesNotContain("TextTrimming=\"CharacterEllipsis\"", SlashMenuSlice(xaml), StringComparison.Ordinal);
        }

        // Sfondo opaco chiaro in XAML e valori scuri dedicati sincronizzati col tema.
        Assert.Contains("x:Key=\"GrailSlashMenuBackgroundBrush\" Color=\"#FFFFFF\"", theme, StringComparison.Ordinal);
        Assert.Contains("res[\"GrailSlashMenuBackgroundBrush\"] = Freeze(0x0F, 0x1D, 0x33)", app, StringComparison.Ordinal);
        Assert.Contains("res[\"GrailSlashMenuTextBrush\"] = Freeze(0xF1, 0xF5, 0xF9)", app, StringComparison.Ordinal);
        Assert.Contains("res[\"GrailSlashMenuSecondaryTextBrush\"] = Freeze(0xCB, 0xD5, 0xE1)", app, StringComparison.Ordinal);
        // Hover + selezione evidente (sfondo e bordo dedicati).
        Assert.Contains("x:Key=\"GrailSlashMenuItemStyle\"", theme, StringComparison.Ordinal);
        Assert.Contains("Property=\"IsMouseOver\"", theme, StringComparison.Ordinal);
        Assert.Contains("Property=\"IsSelected\"", theme, StringComparison.Ordinal);
        Assert.Contains("GrailSlashMenuSelectedBrush", theme, StringComparison.Ordinal);
        Assert.Contains("GrailSlashMenuSelectedBorderBrush", theme, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Task77_SlashSkill_FullInstructionsInFirstPrompt_EvenEmergencyQuota_WithoutLoadSkill()
    {
        SkillService skills = CreateSkillServiceWithActiveSkill();
        string? capturedBody = null;
        int calls = 0;
        using var http = new HttpClient(new StubHandler(async (req, _) =>
        {
            calls++;
            capturedBody = await req.Content!.ReadAsStringAsync();
            return JsonOk("""{"id":"int_ok","outputs":[{"type":"text","text":"Fatto seguendo la skill."}]}""");
        }));

        ChatService chat = CreateChat(http, skills, emergencyQuota: true);
        ChatConversation conv = chat.EnsureActiveConversation();
        ChatTurnResult turn = await chat.SendMessageAsync(
            conv.Id,
            "Usa la skill 'prova-slash': fai il briefing",
            new ChatSendOptions(TriggerSource: "slash", ExplicitSkillSlug: "prova-slash"));

        Assert.True(turn.ApiResult.IsSuccess, turn.ApiResult.Message);
        Assert.Equal(1, calls);
        Assert.NotNull(capturedBody);
        // Istruzioni complete (inizio e fine) già nella prima richiesta.
        Assert.Contains("SKILL INVOCATA ESPLICITAMENTE", capturedBody, StringComparison.Ordinal);
        Assert.Contains("MARCATORE_INIZIO_ISTRUZIONI", capturedBody, StringComparison.Ordinal);
        Assert.Contains("MARCATORE_FINE_ISTRUZIONI", capturedBody, StringComparison.Ordinal);
        // In emergency quota il catalogo metadati resta omesso: la skill da slash no.
        Assert.DoesNotContain("SKILL LOCALI ATTIVE", capturedBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Task77_SlashSkill_Disabled_FailsClosedDeclared_NoProviderCall()
    {
        var skills = new SkillService(Path.Combine(_tempDir, "skills2"), Path.Combine(_tempDir, "skills2-state.json"));
        SkillOperationResult created = skills.CreateFromTemplate(
            "Prova slash", "Skill di prova", "Quando invocata", "Istruzioni di prova.", customSlug: "prova-slash");
        Assert.True(created.IsSuccess, created.Message);
        // Non attivata: lo slash non deve fingere di averla caricata.

        int calls = 0;
        using var http = new HttpClient(new StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(JsonOk("""{"id":"x","outputs":[{"type":"text","text":"mai"}]}"""));
        }));

        ChatService chat = CreateChat(http, skills, emergencyQuota: false);
        ChatConversation conv = chat.EnsureActiveConversation();
        ChatTurnResult turn = await chat.SendMessageAsync(
            conv.Id,
            "Usa la skill 'prova-slash'",
            new ChatSendOptions(TriggerSource: "slash", ExplicitSkillSlug: "prova-slash"));

        Assert.Equal(0, calls);
        Assert.False(turn.ApiResult.IsSuccess);
        Assert.Contains("Non posso usare la skill", turn.ApiResult.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Task77_SlashUi_PassesExplicitSlug_ChatAndWidget()
    {
        string root = FindRepoRoot();
        string chat = Read(root, "src/Grail.App/Views/ChatSectionView.xaml.cs");
        string widget = Read(root, "src/Grail.App/Views/FloatingWidgetWindow.xaml.cs");
        Assert.Contains("explicitSkillSlug: command.Target", chat, StringComparison.Ordinal);
        Assert.Contains("ExplicitSkillSlug: explicitSkillSlug", chat, StringComparison.Ordinal);
        Assert.Contains("explicitSkillSlug: command.Target", widget, StringComparison.Ordinal);
        Assert.Contains("ExplicitSkillSlug: explicitSkillSlug", widget, StringComparison.Ordinal);
    }

    private SkillService CreateSkillServiceWithActiveSkill()
    {
        var skills = new SkillService(Path.Combine(_tempDir, "skills"), Path.Combine(_tempDir, "skills-state.json"));
        SkillOperationResult created = skills.CreateFromTemplate(
            "Prova slash",
            "Skill di prova slash",
            "Quando invocata con slash",
            "MARCATORE_INIZIO_ISTRUZIONI\n1. Raccogli i dati.\n2. Riassumi.\nMARCATORE_FINE_ISTRUZIONI",
            customSlug: "prova-slash");
        Assert.True(created.IsSuccess, created.Message);
        SkillOperationResult enabled = skills.SetSkillEnabled("prova-slash", enabled: true, userReviewedContent: true);
        Assert.True(enabled.IsSuccess, enabled.Message);
        return skills;
    }

    private ChatService CreateChat(HttpClient http, SkillService skills, bool emergencyQuota)
    {
        var protector = new DpapiByteProtector();
        var geminiStore = new GeminiApiKeyStore(
            protector,
            Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + "_gem.dpapi"),
            n => n == GeminiApiKeyStore.ApiKeyEnvVar ? "fake-test-key-7477" : null);
        var brainStore = new BrainConfigStore(
            protector,
            Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + "_brain"),
            _ => null);
        brainStore.SaveSettings(new BrainSettings(
            ActiveProviderMode: AiProviderMode.Gemini,
            EmergencyQuotaMode: emergencyQuota));

        return new ChatService(
            geminiStore,
            new GeminiClient(http),
            new SqliteChatStore(Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + ".db")),
            brainConfigStore: brainStore,
            skillService: skills);
    }

    private static HttpResponseMessage JsonOk(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private static string SlashMenuSlice(string xaml)
    {
        int start = xaml.IndexOf("SlashCommandPopup", StringComparison.Ordinal);
        if (start < 0)
        {
            start = xaml.IndexOf("MiniSlashCommandPopup", StringComparison.Ordinal);
        }

        return start < 0 ? xaml : xaml[start..];
    }

    private static string Read(string root, string relative) =>
        File.ReadAllText(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));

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

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }
}
