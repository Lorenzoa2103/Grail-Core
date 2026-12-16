using GeminiForWindows.Core.Snapshot;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.Tools.Actions;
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

    public static ToolRegistry CreateDefaultRegistry(SystemSnapshotService? snapshotService = null)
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

        return new ToolRegistry(tools);
    }
}
