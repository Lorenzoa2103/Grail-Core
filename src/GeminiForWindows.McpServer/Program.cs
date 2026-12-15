using GeminiForWindows.Core;

namespace GeminiForWindows.McpServer;

public static class Program
{
    public static int Main()
    {
        // Logs go to stderr because MCP reserves stdout for JSON-RPC frames.
        Console.Error.WriteLine($"{AppInfo.Name} MCP server stub (Task 14).");
        return 0;
    }
}
