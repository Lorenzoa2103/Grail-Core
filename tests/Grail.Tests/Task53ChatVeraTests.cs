using Grail.Core.Agent;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.Gemini;
using Grail.Core.Skills;
using Grail.Core.Storage;
using System.Net.Http;

namespace Grail.Tests;

public sealed class Task53ChatVeraTests
{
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

    [Fact]
    public void PlanMode_RenamedEverywhereInSourceAndGuide()
    {
        string root = FindRepoRoot();
        string[] filesToCheck =
        [
            Path.Combine(root, "GUIDA_ALL_USO.md"),
            Path.Combine(root, "src", "Grail.App", "Views", "ChatSectionView.xaml"),
            Path.Combine(root, "src", "Grail.App", "Views", "ChatSectionView.xaml.cs"),
            Path.Combine(root, "src", "Grail.App", "Views", "GuidedSettingsSectionView.xaml"),
            Path.Combine(root, "src", "Grail.App", "Controls", "AgentTimelineControl.xaml"),
            Path.Combine(root, "src", "Grail.Core", "Agent", "AgentModels.cs"),
            Path.Combine(root, "src", "Grail.Core", "Agent", "AgentPlanDetector.cs"),
            Path.Combine(root, "src", "Grail.Core", "Chat", "ChatService.cs")
        ];

        foreach (string file in filesToCheck)
        {
            string content = File.ReadAllText(file);
            Assert.DoesNotContain("modalità piano", content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("modalita piano", content, StringComparison.OrdinalIgnoreCase);
        }

        string chatXaml = File.ReadAllText(Path.Combine(root, "src", "Grail.App", "Views", "ChatSectionView.xaml"));
        Assert.Contains("Content=\"Plan mode\"", chatXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void SlashCommandCatalog_IncludesMandatoryCommands_AndActiveSkills_AndFiltersCorrectly()
    {
        var skills = new List<SkillEntry>
        {
            new("riassunto-pdf", "Riassunto PDF", "Riassume un documento PDF", "Quando chiedi un riassunto", false, true, true, false, false, true, "abc", "Attiva", "OK", ""),
            new("disabilitata", "Disabilitata", "Non deve comparire", "", false, false, false, true, false, true, "def", "Inattiva", "No", "")
        };

        IReadOnlyList<SlashCommandItem> catalog = SlashCommandCatalog.BuildCatalog(skills);

        Assert.Contains(catalog, c => c.Command == "/report");
        Assert.Contains(catalog, c => c.Command == "/plan");
        Assert.Contains(catalog, c => c.Command == "/new");
        Assert.Contains(catalog, c => c.Command == "/rename");
        Assert.Contains(catalog, c => c.Command == "/health");
        Assert.Contains(catalog, c => c.Command == "/disk");
        Assert.Contains(catalog, c => c.Command == "/clean");
        Assert.Contains(catalog, c => c.Command == "/windows");
        Assert.Contains(catalog, c => c.Command == "/agy");
        Assert.Contains(catalog, c => c.Command == "/muse");
        Assert.Contains(catalog, c => c.Command == "/settings");
        Assert.Contains(catalog, c => c.Command == "/help");
        Assert.Contains(catalog, c => c.Command == "/riassunto-pdf" && c.Kind == SlashCommandKind.Skill);
        Assert.DoesNotContain(catalog, c => c.Command == "/disabilitata");

        Assert.Equal(catalog.Count, SlashCommandCatalog.Filter(catalog, "/").Count);
        IReadOnlyList<SlashCommandItem> rep = SlashCommandCatalog.Filter(catalog, "/rep");
        Assert.True(rep.Count >= 1);
        Assert.Equal("/report", rep[0].Command);
        Assert.Empty(SlashCommandCatalog.Filter(catalog, "ciao /report"));
        Assert.Empty(SlashCommandCatalog.Filter(catalog, "/rename nuovo"));

        Assert.True(SlashCommandCatalog.TryParse("/rename   Titolo prova  ", catalog, out SlashCommandItem? cmd, out string args));
        Assert.Equal("/rename", cmd!.Command);
        Assert.Equal("Titolo prova", args);

        string help = SlashCommandCatalog.BuildHelpMarkdown(catalog);
        Assert.Contains("/report", help, StringComparison.Ordinal);
        Assert.Contains("/riassunto-pdf", help, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildConversationTitle_StripsFillers_MapsSlashCommands_AndRespectsWordBoundary()
    {
        Assert.Equal("Stato salute PC", ChatService.BuildConversationTitle("/health"));
        Assert.Equal("Analisi spazio disco", ChatService.BuildConversationTitle("/disk C:\\"));
        Assert.Equal("Pulizia file temporanei", ChatService.BuildConversationTitle("/clean"));
        Assert.Equal("Report stato PC", ChatService.BuildConversationTitle("/report"));

        string stripped = ChatService.BuildConversationTitle("Ciao Grail, per favore puoi controllare lo spazio disco?");
        Assert.Equal("Controllare lo spazio disco?", stripped);

        string longTitle = ChatService.BuildConversationTitle("Spiegami in dettaglio come configurare la sincronizzazione cifrata su GitHub con passphrase");
        Assert.True(longTitle.Length <= 45);
        Assert.EndsWith("…", longTitle, StringComparison.Ordinal);
    }

    [Fact]
    public void SqliteChatStore_ReturnsPreviewAndCount_Renames_AndDeletesConversationWithMessages()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "grail-t53-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new SqliteChatStore(Path.Combine(tempDir, "chat.db"));
            ChatConversation conv = store.CreateConversation();
            Assert.Equal("Nuova chat", conv.Title);

            store.AddMessage(conv.Id, "user", "Primo messaggio di prova");
            store.AddMessage(conv.Id, "model", "Risposta **finale** con dettagli", "gemini-3.8-flash");

            Assert.True(store.UpdateConversationTitle(conv.Id, "Titolo personalizzato"));

            IReadOnlyList<ChatConversation> list = store.GetConversations(10);
            ChatConversation loaded = Assert.Single(list);
            Assert.Equal("Titolo personalizzato", loaded.Title);
            Assert.Equal(2, loaded.MessageCount);
            Assert.Contains("Risposta", loaded.LastMessagePreview, StringComparison.Ordinal);

            Assert.True(store.DeleteConversation(conv.Id));
            Assert.Null(store.GetConversation(conv.Id));
            Assert.Empty(store.GetMessages(conv.Id));
            Assert.False(store.DeleteConversation(conv.Id));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ChatService_DismissAgentRun_SuppressesRunFromBeingConsideredActive()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "grail-t53-svc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new SqliteChatStore(Path.Combine(tempDir, "chat.db"));
            var keyStore = new GeminiApiKeyStore(new NoOpProtector(), Path.Combine(tempDir, "key.bin"), _ => null);
            using var http = new HttpClient();
            var gemini = new GeminiClient(http);
            var service = new ChatService(keyStore, gemini, store);

            Assert.False(service.IsAgentRunDismissed("run-42"));
            service.DismissAgentRun("run-42");
            Assert.True(service.IsAgentRunDismissed("run-42"));
            Assert.False(service.IsAgentRunDismissed("run-43"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void MarkdownParser_Markdig_SupportsQuotesBoldItalicAndTables()
    {
        string md = "> Citazione importante con ***enfasi***\n\n| A | B |\n|---|---|\n| 1 | 2 |";
        IReadOnlyList<MarkdownBlock> blocks = MarkdownDocumentParser.Parse(md);
        Assert.Equal(2, blocks.Count);
        var p = Assert.IsType<MarkdownParagraphBlock>(blocks[0]);
        Assert.Contains(p.Inlines, i => i is MarkdownBoldItalicInline { Text: "enfasi" });
        var table = Assert.IsType<MarkdownTableBlock>(blocks[1]);
        Assert.Equal(2, table.Headers.Count);
        Assert.Single(table.Rows);
    }

    [Fact]
    public void ChatAndWidgetXaml_HaveRequiredTask53Controls()
    {
        string root = FindRepoRoot();
        string chatXaml = File.ReadAllText(Path.Combine(root, "src", "Grail.App", "Views", "ChatSectionView.xaml"));
        Assert.Contains("CollapseSessionsButton", chatXaml, StringComparison.Ordinal);
        Assert.Contains("HoldDuration=\"0:0:0.5\"", chatXaml, StringComparison.Ordinal);
        Assert.Contains("ShowHoldHint=\"False\"", chatXaml, StringComparison.Ordinal);
        Assert.Contains("ScrollViewer.CanContentScroll=\"False\"", chatXaml, StringComparison.Ordinal);
        Assert.Contains("MaxCollapsedHeight=\"360\"", chatXaml, StringComparison.Ordinal);
        Assert.Contains("SlashCommandPopup", chatXaml, StringComparison.Ordinal);
        Assert.Contains("RunDismissed=\"AgentTimeline_RunDismissed\"", chatXaml, StringComparison.Ordinal);

        string widgetXaml = File.ReadAllText(Path.Combine(root, "src", "Grail.App", "Views", "FloatingWidgetWindow.xaml"));
        Assert.Contains("MiniSessionComboBox", widgetXaml, StringComparison.Ordinal);
        Assert.Contains("MiniNewSessionButton", widgetXaml, StringComparison.Ordinal);
        Assert.Contains("ScrollViewer.CanContentScroll=\"False\"", widgetXaml, StringComparison.Ordinal);
        Assert.Contains("MaxCollapsedHeight=\"210\"", widgetXaml, StringComparison.Ordinal);
        Assert.Contains("MiniSlashCommandPopup", widgetXaml, StringComparison.Ordinal);
        Assert.Contains("RunDismissed=\"MiniAgentTimeline_RunDismissed\"", widgetXaml, StringComparison.Ordinal);
    }

    private sealed class NoOpProtector : IByteProtector
    {
        public byte[] Protect(byte[] plainBytes) => (byte[])plainBytes.Clone();
        public byte[] Unprotect(byte[] protectedBytes) => (byte[])protectedBytes.Clone();
    }
}
