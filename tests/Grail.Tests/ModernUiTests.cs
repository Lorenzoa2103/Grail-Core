using System.Text.RegularExpressions;

namespace Grail.Tests;

public sealed class ModernUiTests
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
    public void AppXamlViews_UseModernFluentControls_AndContainNoTechnicalJargon()
    {
        string repoRoot = FindRepoRoot();
        string appDir = Path.Combine(repoRoot, "src", "Grail.App");
        string[] xamlFiles =
        [
            Path.Combine(appDir, "MainWindow.xaml"),
            Path.Combine(appDir, "Views", "TopStatusBarControl.xaml"),
            Path.Combine(appDir, "Views", "ChatSectionView.xaml"),
            Path.Combine(appDir, "Views", "GitHubSyncSectionView.xaml"),
            Path.Combine(appDir, "Views", "AgySectionView.xaml"),
            Path.Combine(appDir, "Views", "AgentLinkSectionView.xaml"),
            Path.Combine(appDir, "Views", "WindowsSettingsSectionView.xaml"),
            Path.Combine(appDir, "Views", "FrontendSectionView.xaml"),
            Path.Combine(appDir, "Views", "GuidedSettingsSectionView.xaml")
        ];

        var forbiddenJargon = new Regex(@"\b(DPAPI|opt-in|envelope|fail-closed|HKCU|PBKDF2|AES-256-GCM)\b", RegexOptions.IgnoreCase);

        bool hasFluentWindow = false;
        bool hasSquashToggle = false;
        bool hasHoldToConfirm = false;
        bool hasChatSkeleton = false;
        bool hasAgySkeleton = false;
        bool hasSettingsNavItem = false;

        foreach (string file in xamlFiles)
        {
            Assert.True(File.Exists(file), $"Expected XAML file to exist: {file}");
            string content = File.ReadAllText(file);

            Assert.DoesNotMatch(forbiddenJargon, content);

            if (file.EndsWith("MainWindow.xaml", StringComparison.OrdinalIgnoreCase))
            {
                hasFluentWindow = content.Contains("ui:FluentWindow", StringComparison.Ordinal) &&
                                  content.Contains("WindowBackdropType=\"Mica\"", StringComparison.Ordinal);
                // Task 69: Impostazioni apre direttamente tutte le voci in ordine.
                hasSettingsNavItem = content.Contains("x:Name=\"NavSettingsItem\"", StringComparison.Ordinal) &&
                                     !content.Contains("SettingsOriginOverlay", StringComparison.Ordinal);
            }

            if (content.Contains("controls:SquashToggleSwitch", StringComparison.Ordinal))
            {
                hasSquashToggle = true;
            }

            // Task 74: hold-to-confirm consentito solo in Backup GitHub (Verifica ultimo report).
            if (content.Contains("controls:HoldToConfirmButton", StringComparison.Ordinal) &&
                !file.EndsWith("GitHubSyncSectionView.xaml", StringComparison.OrdinalIgnoreCase))
            {
                hasHoldToConfirm = true;
            }

            if (file.EndsWith("ChatSectionView.xaml", StringComparison.OrdinalIgnoreCase))
            {
                hasChatSkeleton = content.Contains("controls:SkeletonPlaceholder", StringComparison.Ordinal);
            }

            if (file.EndsWith("AgySectionView.xaml", StringComparison.OrdinalIgnoreCase))
            {
                hasAgySkeleton = content.Contains("controls:SkeletonPlaceholder", StringComparison.Ordinal);
            }
        }

        Assert.True(hasFluentWindow, "MainWindow must use WPF-UI FluentWindow with Mica backdrop.");
        Assert.True(hasSettingsNavItem, "MainWindow must open Settings directly with all items in order (Task 69).");
        Assert.True(hasSquashToggle, "App views must use SquashToggleSwitch.");
        Assert.False(hasHoldToConfirm, "Hold-to-confirm only on Verifica ultimo report (Task 74); none elsewhere (Task 71).");
        Assert.True(hasChatSkeleton, "ChatSectionView must include SkeletonPlaceholder for waiting state.");
        Assert.True(hasAgySkeleton, "AgySectionView must include SkeletonPlaceholder for waiting state.");
    }

    [Fact]
    public void DashboardTemplates_UseSpartanAndTailwind_AndAvoidTechnicalJargon()
    {
        string repoRoot = FindRepoRoot();
        string dashDir = Path.Combine(repoRoot, "src", "Grail.Dashboard");
        string pkgJson = File.ReadAllText(Path.Combine(dashDir, "package.json"));

        Assert.Contains("@spartan-ng/brain", pkgJson, StringComparison.Ordinal);
        Assert.Contains("\"tailwindcss\"", pkgJson, StringComparison.Ordinal);
        Assert.DoesNotContain("primeng", pkgJson, StringComparison.OrdinalIgnoreCase);

        string[] templateFiles =
        [
            Path.Combine(dashDir, "src", "app", "app.html"),
            Path.Combine(dashDir, "src", "app", "pages", "status-page.ts"),
            Path.Combine(dashDir, "src", "app", "pages", "reports-page.ts"),
            Path.Combine(dashDir, "src", "app", "pages", "diff-page.ts"),
            Path.Combine(dashDir, "src", "app", "pages", "audit-page.ts")
        ];

        var forbiddenVisibleJargon = new Regex(@"\b(DPAPI|opt-in|fail-closed|Zero-cleartext|AES-256-GCM|PBKDF2)\b", RegexOptions.IgnoreCase);
        foreach (string file in templateFiles)
        {
            string content = File.ReadAllText(file);
            Assert.DoesNotMatch(forbiddenVisibleJargon, content);
        }
    }
}

