using GeminiForWindows.Core.Antigravity;
using GeminiForWindows.Core.Elevated;
using GeminiForWindows.Core.Settings;
using GeminiForWindows.Core.Snapshot;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.Tools.Actions;
using GeminiForWindows.Tools.Elevated;
using GeminiForWindows.Tools.Settings;
using GeminiForWindows.Tools.Snapshot;
using GeminiForWindows.Tools.System;

namespace GeminiForWindows.Tools;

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
        ElevatedHelperClientService? elevatedHelperService = null)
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

        return new ToolRegistry(tools);
    }
}
