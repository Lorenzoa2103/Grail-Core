using System.Buffers.Binary;
using Grail.Core.Presence;

namespace Grail.Tests;

public sealed class PresenceWidgetTests
{
    [Fact]
    public void PresenceSettings_Normalize_ClampsOrbSize_AndDropsNonFiniteCoordinates()
    {
        var raw = new PresenceSettings
        {
            WidgetEnabled = true,
            OrbSize = 999,
            WidgetTopmost = false,
            WidgetLeft = double.NaN,
            WidgetTop = double.PositiveInfinity
        };

        PresenceSettings normalized = raw.Normalize();
        Assert.Equal(PresenceSettings.MaxOrbSize, normalized.OrbSize);
        Assert.Null(normalized.WidgetLeft);
        Assert.Null(normalized.WidgetTop);

        PresenceSettings tooSmall = (new PresenceSettings { OrbSize = 5 }).Normalize();
        Assert.Equal(PresenceSettings.MinOrbSize, tooSmall.OrbSize);
    }

    [Fact]
    public void PresenceConfigStore_RoundTrips_AndHandlesMissingOrCorruptFile()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "grail-presence-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string path = Path.Combine(tempDir, "presence_config.json");

        try
        {
            var store = new PresenceConfigStore(path);

            PresenceSettings missing = store.LoadSettings();
            Assert.Equal(PresenceSettings.Default, missing);

            PresenceSettings saved = store.SaveSettings(new PresenceSettings
            {
                WidgetEnabled = false,
                OrbSize = 72,
                WidgetTopmost = false,
                WidgetLeft = 123.46,
                WidgetTop = 456.78
            });
            Assert.Equal(123.5, saved.WidgetLeft);
            Assert.Equal(456.8, saved.WidgetTop);

            PresenceSettings loaded = store.LoadSettings();
            Assert.False(loaded.WidgetEnabled);
            Assert.Equal(72, loaded.OrbSize);
            Assert.False(loaded.WidgetTopmost);
            Assert.Equal(123.5, loaded.WidgetLeft);
            Assert.Equal(456.8, loaded.WidgetTop);

            File.WriteAllText(path, "{ invalid json");
            Assert.Equal(PresenceSettings.Default, store.LoadSettings());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void PresenceLayout_ClampOrbPosition_DefaultsBottomRight_AndClampsMultiMonitor()
    {
        var primary = new ScreenRect(0, 0, 1920, 1040);
        var secondary = new ScreenRect(1920, 0, 1440, 860);
        IReadOnlyList<ScreenRect> all = [primary, secondary];

        WidgetPosition def = PresenceLayout.ClampOrbPosition(null, null, 56, primary, all, margin: 20);
        Assert.Equal(1920 - 56 - 20, def.Left);
        Assert.Equal(1040 - 56 - 20, def.Top);

        WidgetPosition offLeft = PresenceLayout.ClampOrbPosition(-500, -200, 56, primary, all);
        Assert.Equal(0, offLeft.Left);
        Assert.Equal(0, offLeft.Top);

        WidgetPosition onSecond = PresenceLayout.ClampOrbPosition(4000, 999, 56, primary, all);
        Assert.Equal(1920 + 1440 - 56, onSecond.Left);
        Assert.Equal(860 - 56, onSecond.Top);
    }

    [Theory]
    [InlineData(10, 10)]       // top-left
    [InlineData(1850, 10)]     // top-right
    [InlineData(10, 970)]      // bottom-left
    [InlineData(1850, 970)]    // bottom-right
    public void PresenceLayout_ComputeExpandedPanelPosition_StaysWithinWorkArea(double orbLeft, double orbTop)
    {
        var area = new ScreenRect(0, 0, 1920, 1040);
        const double panelW = 368;
        const double panelH = 468;
        const double margin = 12;

        WidgetPosition pos = PresenceLayout.ComputeExpandedPanelPosition(orbLeft, orbTop, 56, panelW, panelH, area, margin);
        Assert.InRange(pos.Left, area.Left + margin, area.Right - panelW - margin);
        Assert.InRange(pos.Top, area.Top + margin, area.Bottom - panelH - margin);
    }

    [Fact]
    public void OfficialIconAssets_ExistAndContainValidPngAndMultiResIco()
    {
        string repoRoot = FindRepoRoot();
        string pngPath = Path.Combine(repoRoot, "src", "Grail.App", "Assets", "grail-icon.png");
        string icoPath = Path.Combine(repoRoot, "src", "Grail.App", "Assets", "grail.ico");
        string csproj = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.App", "Grail.App.csproj"));

        Assert.True(File.Exists(pngPath), "Missing grail-icon.png");
        Assert.True(File.Exists(icoPath), "Missing grail.ico");

        byte[] png = File.ReadAllBytes(pngPath);
        Assert.True(png.Length > 24);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);
        int width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4));
        int height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4));
        Assert.Equal(256, width);
        Assert.Equal(256, height);

        byte[] ico = File.ReadAllBytes(icoPath);
        Assert.True(ico.Length > 22);
        ushort reserved = BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(0, 2));
        ushort type = BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(2, 2));
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(4, 2));
        Assert.Equal(0, reserved);
        Assert.Equal(1, type);
        Assert.True(count >= 5, $"Expected multi-resolution ICO, found {count} entries.");

        var dims = new HashSet<int>();
        for (int i = 0; i < count; i++)
        {
            byte w = ico[6 + (i * 16)];
            dims.Add(w == 0 ? 256 : w);
        }

        Assert.Contains(16, dims);
        Assert.Contains(32, dims);
        Assert.Contains(256, dims);

        Assert.Contains("<ApplicationIcon>Assets\\grail.ico</ApplicationIcon>", csproj, StringComparison.Ordinal);
        Assert.Contains("Assets\\grail.ico", csproj, StringComparison.Ordinal);
        Assert.Contains("Assets\\grail-icon.png", csproj, StringComparison.Ordinal);
        Assert.Contains("<ApplicationHighDpiMode>PerMonitorV2</ApplicationHighDpiMode>", csproj, StringComparison.Ordinal);
    }

    [Fact]
    public void AppXamlAndTray_IncludePresenceControlsAndOfficialIcon()
    {
        string repoRoot = FindRepoRoot();
        string guidedXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.App", "Views", "GuidedSettingsSectionView.xaml"));
        string mainXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.App", "MainWindow.xaml"));
        string guideXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.App", "Views", "GuideWindow.xaml"));
        string widgetXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.App", "Views", "FloatingWidgetWindow.xaml"));
        string trayCs = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.App", "Native", "TrayIconController.cs"));
        string skeletonCs = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.App", "Controls", "SkeletonPlaceholder.xaml.cs"));

        Assert.Contains("x:Name=\"PresenceTab\"", guidedXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"PresenceWidgetEnabledToggle\"", guidedXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"PresenceWidgetTopmostToggle\"", guidedXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"PresenceOrbSizeSlider\"", guidedXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"OpenWindowsTaskbarSettingsButton\"", guidedXaml, StringComparison.Ordinal);

        Assert.Contains("Icon=\"pack://application:,,,/Assets/grail.ico\"", mainXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"MenuPresenceDot\"", mainXaml, StringComparison.Ordinal);
        Assert.Contains("Icon=\"pack://application:,,,/Assets/grail.ico\"", guideXaml, StringComparison.Ordinal);

        Assert.Contains("x:Name=\"OrbView\"", widgetXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"MiniChatView\"", widgetXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"OpenFullWindowButton\"", widgetXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"CloseMiniChatButton\"", widgetXaml, StringComparison.Ordinal);
        Assert.Contains("MarkdownMessageView", widgetXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("RepeatBehavior=\"Forever\"", widgetXaml, StringComparison.Ordinal);

        Assert.Contains("MouseButtons.Left", trayCs, StringComparison.Ordinal);
        Assert.Contains("Osservatore PC", trayCs, StringComparison.Ordinal);
        Assert.Contains("widget volante", trayCs, StringComparison.Ordinal);
        Assert.Contains("Stop emergenza", trayCs, StringComparison.Ordinal);
        Assert.Contains("Esci", trayCs, StringComparison.Ordinal);

        Assert.Contains("IsVisibleChanged", skeletonCs, StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Grail.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate Grail.slnx.");
    }
}
