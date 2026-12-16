namespace Grail.Core;

public static class AppInfo
{
    public const string Name = "Grail";
    public static string Version => typeof(AppInfo).Assembly.GetName().Version?.ToString() ?? "1.0.0";
}

