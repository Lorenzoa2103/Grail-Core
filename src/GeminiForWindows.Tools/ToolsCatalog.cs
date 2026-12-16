using GeminiForWindows.Core.Tools;
using GeminiForWindows.Tools.Actions;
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

    public static ToolRegistry CreateDefaultRegistry() =>
        new([
            new GetSystemStatusTool(),
            new ListProcessesTool(),
            new ListServicesTool(),
            new ReadEventLogTool(),
            new ListInstalledAppsTool(),
            new ListStartupItemsTool(),
            new StartAppTool(),
            new KillProcessTool()
        ]);
}
