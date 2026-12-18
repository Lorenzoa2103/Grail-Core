using System.Text.RegularExpressions;
using Grail.Core.Config;

namespace Grail.Tests;

public sealed class Task52UiUxReportTests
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
    public void SettingsNavigationCatalog_HasUniqueKeys_NoNumericPrefixes_AndHidesAdvancedByDefault()
    {
        Assert.Equal(20, SettingsNavigationCatalog.All.Count);
        Assert.Equal(
            SettingsNavigationCatalog.All.Count,
            SettingsNavigationCatalog.All.Select(i => i.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var leadingNumber = new Regex(@"^\d+[\.\-\)]\s*");
        foreach (SettingsNavigationItem item in SettingsNavigationCatalog.All)
        {
            Assert.DoesNotMatch(leadingNumber, item.Title);
            Assert.DoesNotMatch(leadingNumber, item.Group);
            Assert.False(string.IsNullOrWhiteSpace(item.Description));
        }

        IReadOnlyList<SettingsNavigationItem> basicOnly = SettingsNavigationCatalog.Filter(query: "", showAdvanced: false);
        IReadOnlyList<SettingsNavigationItem> allItems = SettingsNavigationCatalog.Filter(query: "", showAdvanced: true);

        Assert.Equal(20, allItems.Count);
        Assert.All(basicOnly, i => Assert.False(i.IsAdvanced));
        Assert.True(basicOnly.Count < allItems.Count);
        Assert.Contains(basicOnly, i => i.Key == "gemini");
        Assert.Contains(allItems, i => i.Key == "checklist");
        Assert.DoesNotContain(basicOnly, i => i.Key == "checklist");
        Assert.DoesNotContain(basicOnly, i => i.Key == "agy");
        Assert.DoesNotContain(basicOnly, i => i.Key == "worker");
    }

    [Fact]
    public void SettingsNavigationCatalog_SearchFindsBasicAndAdvanced_AndResolvesLegacyAliases()
    {
        // Search reveals advanced entries even when showAdvanced is false.
        IReadOnlyList<SettingsNavigationItem> n8nResults = SettingsNavigationCatalog.Filter("n8n", showAdvanced: false);
        Assert.Contains(n8nResults, i => i.Key == "worker");

        IReadOnlyList<SettingsNavigationItem> ollamaResults = SettingsNavigationCatalog.Filter("ollama", showAdvanced: false);
        Assert.Contains(ollamaResults, i => i.Key == "gemini");

        IReadOnlyList<SettingsNavigationItem> emptyResults = SettingsNavigationCatalog.Filter("zzzz-inesistente-999", showAdvanced: true);
        Assert.Empty(emptyResults);

        Assert.Equal("gemini", SettingsNavigationCatalog.ResolveKey("ai"));
        Assert.Equal("checklist", SettingsNavigationCatalog.ResolveKey("collaudo"));
        Assert.Equal("worker", SettingsNavigationCatalog.ResolveKey("automazioni"));
        Assert.Equal("remote", SettingsNavigationCatalog.ResolveKey("rustdesk"));
        Assert.Equal("deps", SettingsNavigationCatalog.ResolveKey("sentry"));
        Assert.Equal(SettingsNavigationCatalog.DefaultKey, SettingsNavigationCatalog.ResolveKey("unknown-key"));
    }

    [Fact]
    public void WpfViews_UseNavigationView_SingleReportTab_NoChatFunctionButtons_AndNoNumberedMenus()
    {
        string repoRoot = FindRepoRoot();
        string appDir = Path.Combine(repoRoot, "src", "Grail.App");

        string mainXaml = File.ReadAllText(Path.Combine(appDir, "MainWindow.xaml"));
        string settingsXaml = File.ReadAllText(Path.Combine(appDir, "Views", "GuidedSettingsSectionView.xaml"));
        string chatXaml = File.ReadAllText(Path.Combine(appDir, "Views", "ChatSectionView.xaml"));
        string githubXaml = File.ReadAllText(Path.Combine(appDir, "Views", "GitHubSyncSectionView.xaml"));
        string reportXaml = File.ReadAllText(Path.Combine(appDir, "Views", "ReportSectionView.xaml"));

        // WPF-UI NavigationView used in both shell and redesigned settings.
        Assert.Contains("<ui:NavigationView x:Name=\"RootNavigation\"", mainXaml, StringComparison.Ordinal);
        Assert.Contains("<ui:NavigationView x:Name=\"SettingsNavigation\"", settingsXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"SettingsSearchBox\"", settingsXaml, StringComparison.Ordinal);

        // Single Report tab with clear explanation and single Capture button; Muse summary is automatic (Task 61).
        Assert.Contains("<views:ReportSectionView x:Name=\"ReportView\"", mainXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"CaptureReportButton\"", reportXaml, StringComparison.Ordinal);
        Assert.Contains("Content=\"Acquisisci report\"", reportXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("SendSummaryToMuseToggle", reportXaml, StringComparison.Ordinal);
        Assert.Contains("Cos'è il report e cosa contiene", reportXaml, StringComparison.Ordinal);
        Assert.Contains("Cosa NON include mai", reportXaml, StringComparison.Ordinal);

        // No report/function buttons in chat header; responsive WrapPanel + sessions toggle present.
        Assert.DoesNotContain("SnapshotButton", chatXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("SnapshotDiffButton", chatXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("VoiceToggleButton", chatXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"ToggleSessionsButton\"", chatXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"ChatMicButton\"", chatXaml, StringComparison.Ordinal);

        // No duplicate create/diff report buttons or redundant save schedule button in GitHub Sync view.
        Assert.DoesNotContain("CreateSnapshotButton", githubXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("CheckDiffButton", githubXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("SaveAutoBackupButton", githubXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"OpenReportSectionButton\"", githubXaml, StringComparison.Ordinal);

        // No numbered tab headers or Passo N headings in settings, and no numbered Browser item in quick menu.
        Assert.DoesNotMatch(new Regex(@"Header=""\d+\."), settingsXaml);
        Assert.DoesNotMatch(new Regex(@"Text=""Passo \d+"), settingsXaml);
        Assert.DoesNotContain("15. Browser", mainXaml, StringComparison.Ordinal);

        // No technical jargon in new Report view.
        var forbiddenJargon = new Regex(@"\b(DPAPI|opt-in|envelope|fail-closed|HKCU|PBKDF2|AES-256-GCM)\b", RegexOptions.IgnoreCase);
        Assert.DoesNotMatch(forbiddenJargon, reportXaml);
    }

    [Fact]
    public void WpfAndDashboard_ShareGrailAzureAccentPalette()
    {
        string repoRoot = FindRepoRoot();
        string themeXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.App", "Themes", "GrailFluentTheme.xaml"));
        string appCs = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.App", "App.xaml.cs"));
        string dashCss = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.Dashboard", "src", "styles.css"));

        Assert.Contains("#0284C7", themeXaml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0x02, 0x84, 0xC7", appCs, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0x38, 0xBD, 0xF8", appCs, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("--accent: #0284c7", dashCss, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("--accent: #38bdf8", dashCss, StringComparison.OrdinalIgnoreCase);
    }
}
