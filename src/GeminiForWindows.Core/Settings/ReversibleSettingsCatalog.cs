namespace GeminiForWindows.Core.Settings;

/// <summary>
/// Closed, typed list of per-user Windows settings the agent may change. Every entry is an HKCU DWORD
/// with an explicit set of allowed values; nothing here requires administrator privileges.
/// Adding a setting means adding code here (reviewed), never accepting a key/value from the model.
/// </summary>
public static class ReversibleSettingsCatalog
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string ExplorerAdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string PushNotificationsKey = @"Software\Microsoft\Windows\CurrentVersion\PushNotifications";
    private const string ColorSetArea = "ImmersiveColorSet";

    public static IReadOnlyList<ReversibleSettingDefinition> All { get; } =
    [
        new("apps_theme", "Tema app (chiaro/scuro)", PersonalizeKey, "AppsUseLightTheme", 1,
            [new("light", 1), new("dark", 0)], ColorSetArea),
        new("system_theme", "Tema di sistema (barra/Start)", PersonalizeKey, "SystemUsesLightTheme", 1,
            [new("light", 1), new("dark", 0)], ColorSetArea),
        new("transparency_effects", "Effetti trasparenza", PersonalizeKey, "EnableTransparency", 1,
            [new("on", 1), new("off", 0)], ColorSetArea),
        new("file_extensions", "Estensioni file in Esplora file", ExplorerAdvancedKey, "HideFileExt", 1,
            [new("shown", 0), new("hidden", 1)]),
        new("hidden_files", "File nascosti in Esplora file", ExplorerAdvancedKey, "Hidden", 2,
            [new("shown", 1), new("hidden", 2)]),
        new("taskbar_alignment", "Allineamento barra applicazioni", ExplorerAdvancedKey, "TaskbarAl", 1,
            [new("left", 0), new("center", 1)]),
        new("toast_notifications", "Notifiche toast", PushNotificationsKey, "ToastEnabled", 1,
            [new("on", 1), new("off", 0)])
    ];

    public static bool TryGet(string? id, out ReversibleSettingDefinition? definition)
    {
        definition = string.IsNullOrWhiteSpace(id)
            ? null
            : All.FirstOrDefault(d => string.Equals(d.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
        return definition is not null;
    }
}

