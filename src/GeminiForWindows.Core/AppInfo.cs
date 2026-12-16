namespace GeminiForWindows.Core;

public static class AppInfo
{
    public const string Name = "GeminiForWindows";
    public static string Version => typeof(AppInfo).Assembly.GetName().Version?.ToString() ?? "1.0.0";
}

