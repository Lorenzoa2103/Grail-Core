using Grail.Core.Antigravity;
using Grail.Core.Elevated;
using Grail.Core.FileNavigation;
using Grail.Core.Power;
using Grail.Core.Settings;
using Grail.Core.Snapshot;
using Grail.Core.Tools;
using Grail.Core.UiAutomation;
using Grail.Tools.Actions;
using Grail.Tools.Elevated;
using Grail.Tools.FileNavigation;
using Grail.Tools.Settings;
using Grail.Tools.Snapshot;
using Grail.Tools.System;
using Grail.Tools.UiAutomation;

namespace Grail.Tools;

public static class ToolsCatalog
{
    public const string Platform = "windows";

    public static ToolRegistry CreateReadOnlyRegistry() =>
        new([
            new GetSystemStatusTool(),
            new ListProcessesTool(),
            new ListServicesTool()
        ]);

    public static ToolRegistry CreateDefaultRegistry(
        SystemSnapshotService? snapshotService = null,
        AntigravityCliService? antigravityCliService = null,
        ReversibleSettingsService? settingsService = null,
        ElevatedHelperClientService? elevatedHelperService = null,
        UiAutomationService? uiAutomationService = null,
        FileNavigationService? fileNavigationService = null,
        SystemPowerService? powerService = null)
    {
        var tools = new List<IAgentTool>
        {
            new GetSystemStatusTool(),
            new ListProcessesTool(),
            new ListServicesTool(),
            new ReadEventLogTool(),
            new ListInstalledAppsTool(),
            new ListStartupItemsTool(),
            new StartAppTool(),
            new KillProcessTool()
        };

        if (snapshotService is not null)
        {
            tools.Add(new CaptureSystemSnapshotTool(snapshotService));
            tools.Add(new CompareSystemSnapshotsTool(snapshotService));
            tools.Add(new VerifySnapshotChainTool(snapshotService));
        }

        if (antigravityCliService is not null)
        {
            tools.Add(new RunAntigravityCliTool(antigravityCliService));
        }

        if (settingsService is not null)
        {
            tools.Add(new ListWindowsSettingsTool(settingsService));
            tools.Add(new SetWindowsSettingTool(settingsService));
            tools.Add(new UndoWindowsSettingTool(settingsService));
        }

        if (elevatedHelperService is not null)
        {
            tools.Add(new ElevatedHelperTool(elevatedHelperService));
        }

        if (uiAutomationService is not null)
        {
            tools.Add(new UiListWindowsTool(uiAutomationService));
            tools.Add(new UiGetWindowControlsTool(uiAutomationService));
            tools.Add(new UiClickControlTool(uiAutomationService));
            tools.Add(new UiSetControlTextTool(uiAutomationService));
            tools.Add(new UiCaptureScreenshotFallbackTool(uiAutomationService));
            tools.Add(new UiComputerUseFallbackTool(uiAutomationService));
        }

        if (fileNavigationService is not null)
        {
            tools.Add(new ListDirectoryTool(fileNavigationService));
            tools.Add(new SearchFilesTool(fileNavigationService));
            tools.Add(new GetFileInfoTool(fileNavigationService));
            tools.Add(new OpenInExplorerTool(fileNavigationService));
        }

        if (powerService is not null)
        {
            tools.Add(new SuspendPcTool(powerService));
        }

        return new ToolRegistry(tools);
    }
}
