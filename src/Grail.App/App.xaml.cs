using System.IO;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Windows.Media;
using Grail.Tools.System;
using Wpf.Ui.Appearance;

namespace Grail.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    public enum ThemePreference
    {
        System,
        Light,
        Dark
    }

    public static ThemePreference CurrentThemePreference { get; private set; } = ThemePreference.System;

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) => LogCrash(args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) => { LogCrash(args.Exception); args.SetObserved(); };
        base.OnStartup(e);

        try { ApplicationThemeManager.Changed += OnApplicationThemeChanged; ApplyThemePreference(ThemePreference.System); } catch (Exception ex) { LogCrash(ex); }

        bool startInBackground = e.Args.Any(arg =>
            string.Equals(arg, WindowsStartupManager.BackgroundStartupArg, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase));

        var mainWindow = new MainWindow(startedWithWindows: startInBackground);
        MainWindow = mainWindow;

        if (startInBackground)
        {
            // Create the Win32 handle without showing the window so global hotkeys, tray icon,
            // and supervised background services initialize cleanly in background at Windows login.
            _ = new WindowInteropHelper(mainWindow).EnsureHandle();
        }
        else
        {
            mainWindow.Show();
        }
    }

    public static void ApplyThemePreference(ThemePreference preference)
    {
        CurrentThemePreference = preference;
        switch (preference)
        {
            case ThemePreference.Light:
                ApplicationThemeManager.Apply(ApplicationTheme.Light, Wpf.Ui.Controls.WindowBackdropType.Mica, true);
                SyncCustomThemeBrushes(isDark: false);
                break;
            case ThemePreference.Dark:
                ApplicationThemeManager.Apply(ApplicationTheme.Dark, Wpf.Ui.Controls.WindowBackdropType.Mica, true);
                SyncCustomThemeBrushes(isDark: true);
                break;
            default:
                ApplicationThemeManager.ApplySystemTheme();
                SyncCustomThemeBrushes(ApplicationThemeManager.GetAppTheme() == ApplicationTheme.Dark);
                break;
        }
    }

    private static void OnApplicationThemeChanged(ApplicationTheme currentApplicationTheme, Color systemAccent)
    {
        SyncCustomThemeBrushes(currentApplicationTheme == ApplicationTheme.Dark);
    }

    public static void SyncCustomThemeBrushes(bool isDark)
    {
        if (Current?.Resources is null)
        {
            return;
        }

        ResourceDictionary res = Current.Resources;
        if (isDark)
        {
            res["GrailAccentBrush"] = Freeze(0x38, 0xBD, 0xF8);
            res["GrailAccentSoftBrush"] = Freeze(0x28, 0x38, 0xBD, 0xF8);
            res["GrailToggleTrackOffBrush"] = Freeze(0x33, 0x41, 0x55);
            res["GrailToggleTrackBorderBrush"] = Freeze(0x47, 0x55, 0x69);
            res["GrailDangerBrush"] = Freeze(0xF8, 0x71, 0x71);
            res["GrailDangerSoftBrush"] = Freeze(0x28, 0xEF, 0x44, 0x44);
            res["GrailDangerBorderBrush"] = Freeze(0x70, 0xEF, 0x44, 0x44);
            res["GrailDangerFillBrush"] = Freeze(0x66, 0xEF, 0x44, 0x44);
            res["GrailSidebarBackgroundBrush"] = Freeze(0xB8, 0x16, 0x1C, 0x26);
            res["GrailTopbarBackgroundBrush"] = Freeze(0xC0, 0x16, 0x1C, 0x26);
            res["GrailPopupBackgroundBrush"] = Freeze(0xF5, 0x1E, 0x25, 0x32);
            res["GrailCardHighlightBgBrush"] = Freeze(0x26, 0x38, 0xBD, 0xF8);
            res["GrailCardHighlightBorderBrush"] = Freeze(0x60, 0x38, 0xBD, 0xF8);
            res["GrailSkeletonBaseColor"] = Color.FromArgb(0x2A, 0x94, 0xA3, 0xB8);
            res["GrailSkeletonHighlightColor"] = Color.FromArgb(0x5A, 0xCB, 0xD5, 0xE1);
        }
        else
        {
            res["GrailAccentBrush"] = Freeze(0x25, 0x63, 0xEB);
            res["GrailAccentSoftBrush"] = Freeze(0x1E, 0x25, 0x63, 0xEB);
            res["GrailToggleTrackOffBrush"] = Freeze(0xCB, 0xD5, 0xE1);
            res["GrailToggleTrackBorderBrush"] = Freeze(0x94, 0xA3, 0xB8);
            res["GrailDangerBrush"] = Freeze(0xDC, 0x26, 0x26);
            res["GrailDangerSoftBrush"] = Freeze(0x1E, 0xDC, 0x26, 0x26);
            res["GrailDangerBorderBrush"] = Freeze(0x66, 0xDC, 0x26, 0x26);
            res["GrailDangerFillBrush"] = Freeze(0x55, 0xDC, 0x26, 0x26);
            res["GrailSidebarBackgroundBrush"] = Freeze(0xCC, 0xF8, 0xFA, 0xFC);
            res["GrailTopbarBackgroundBrush"] = Freeze(0xCC, 0xF8, 0xFA, 0xFC);
            res["GrailPopupBackgroundBrush"] = Freeze(0xFA, 0xFF, 0xFF, 0xFF);
            res["GrailCardHighlightBgBrush"] = Freeze(0x16, 0x25, 0x63, 0xEB);
            res["GrailCardHighlightBorderBrush"] = Freeze(0x50, 0x25, 0x63, 0xEB);
            res["GrailSkeletonBaseColor"] = Color.FromArgb(0x24, 0x64, 0x74, 0x8B);
            res["GrailSkeletonHighlightColor"] = Color.FromArgb(0x4E, 0x94, 0xA3, 0xB8);
        }
    }

    private static SolidColorBrush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush Freeze(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogCrash(e.Exception);
        MessageBox.Show("Grail ha riscontrato un errore. Dettagli salvati in %LOCALAPPDATA%\\Grail\\crash.log", "Grail", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    internal static void LogCrash(Exception? ex)
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grail");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"), $"[{DateTimeOffset.Now:O}] {ex}\n\n");
        }
        catch { }
    }
}
