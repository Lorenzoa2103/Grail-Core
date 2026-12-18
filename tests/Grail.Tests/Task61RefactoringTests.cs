using Grail.Core.Observer;
using Grail.Core.Vision;

namespace Grail.Tests;

public sealed class Task61RefactoringTests
{
    [Fact]
    public void EyesAndObserver_AreAlwaysOnAfterNormalize()
    {
        Assert.True(new CopilotEyesSettings(Enabled: false).Normalize().Enabled);
        ObserverSettings observer = new ObserverSettings(
            Enabled: false,
            RunOnStartup: false,
            IntervalMinutes: 15,
            Profile: ObserverProfile.Custom).Normalize();
        Assert.True(observer.Enabled);
        Assert.True(observer.RunOnStartup);
        Assert.Equal(ObserverProfile.Balanced, observer.Profile);
        Assert.Equal(60, observer.IntervalMinutes);
    }

    [Fact]
    public void SharpCuts_ArePresentInSource()
    {
        string root = FindRepoRoot();
        string backend = File.ReadAllText(Path.Combine(root, "src/Grail.Backend/Program.cs"));
        Assert.DoesNotContain("/api/pc2/screen/lease", backend);
        Assert.DoesNotContain("/api/pc2/screen/frame", backend);

        string dashboardApi = File.ReadAllText(Path.Combine(root,
            "src/Grail.Dashboard/src/app/services/backend-api.service.ts"));
        Assert.Contains("allowCloudFallback = true", dashboardApi);
        Assert.Contains("tailscale_direct_required", dashboardApi);

        string frontend = File.ReadAllText(Path.Combine(root,
            "src/Grail.App/Views/FrontendSectionView.xaml"));
        Assert.Contains("Verifica Tailscale e dashboard", frontend);
        Assert.Contains("Copia indirizzo", frontend);
        Assert.Contains("HTTPS Certificates", frontend);

        string remoteAccess = File.ReadAllText(Path.Combine(root,
            "src/Grail.App/Views/RemoteAccessControl.xaml"));
        Assert.DoesNotContain("TailscaleDirectEnabledToggle", remoteAccess);

        Assert.True(File.Exists(Path.Combine(root,
            "src/Grail.Core/Sync/UnifiedReportPipelineService.cs")));
        Assert.True(File.Exists(Path.Combine(root, "docs/REFACTORING_MAP.md")));
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TASKS.md")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("Repo root not found.");
    }
}
