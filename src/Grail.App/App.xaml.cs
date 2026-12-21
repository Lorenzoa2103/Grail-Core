using System.IO;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Windows.Media;
using Grail.Core;
using Grail.Core.Integrations;
using Grail.Core.Security;
using Grail.Tools.System;
using Grail.Tools.Vision;
using Sentry;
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
    public static CrashReportingConfigStore CrashReportingStore { get; } = new();
    private static readonly Lock SentryGate = new();
    private static IDisposable? _sentryHandle;
    private static bool _sentryActive;

    public static bool IsCrashReportingActive
    {
        get { lock (SentryGate) { return _sentryActive; } }
    }

    public static void RefreshCrashReporting()
    {
        lock (SentryGate)
        {
            _sentryHandle?.Dispose();
            _sentryHandle = null;
            _sentryActive = false;

            CrashReportingSettings cfg = CrashReportingStore.Load();
            string? dsn = CrashReportingStore.ResolveEffectiveDsn();
            if (!cfg.Enabled || string.IsNullOrWhiteSpace(dsn))
            {
                return;
            }

            try
            {
                _sentryHandle = SentrySdk.Init(options =>
                {
                    options.Dsn = dsn;
                    options.SendDefaultPii = false;
                    options.AutoSessionTracking = false;
                    options.AttachStacktrace = true;
                    options.IsGlobalModeEnabled = true;
                    options.Release = $"{AppInfo.Name}@{AppInfo.Version}";
                    options.ServerName = null;
                    options.SetBeforeSend((ev, _) =>
                    {
                        ev.ServerName = null;
                        ev.User = new SentryUser();
                        ev.Request = new SentryRequest();
                        ev.SetExtra("privacy_mode", "no_pii");
                        if (ev.Message?.Formatted is not null)
                        {
                            ev.Message = new SentryMessage
                            {
                                Formatted = SecretRedactor.Redact(ev.Message.Formatted, null)
                            };
                        }
                        return ev;
                    });
                });
                _sentryActive = true;
            }
            catch
            {
                _sentryHandle = null;
                _sentryActive = false;
            }
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        RefreshCrashReporting();
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) => LogCrash(args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) => { LogCrash(args.Exception); args.SetObserved(); };
        base.OnStartup(e);

        try { ApplicationThemeManager.Changed += OnApplicationThemeChanged; ApplyThemePreference(ThemePreference.System); } catch (Exception ex) { LogCrash(ex); }

        bool startInBackground = e.Args.Any(arg =>
            string.Equals(arg, WindowsStartupManager.BackgroundStartupArg, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase));

        var mainWindow = new MainWindow();
        MainWindow = mainWindow;

        if (startInBackground)
        {
            // Create the Win32 handle without showing the window so global hotkeys and tray icon
            // initialize cleanly in background at Windows login.
            _ = new WindowInteropHelper(mainWindow).EnsureHandle();
        }
        else
        {
            mainWindow.Show();
        }

        // Task 76: se agent-desktop (occhi) manca accanto a Grail, lo scarica
        // da solo al primo avvio, in background, senza bloccare l'apertura.
        _ = Task.Run(async () =>
        {
            try { await AgentDesktopInstaller.EnsureInstalledAsync(); }
            catch { /* dichiarato in Dipendenze / dagli occhi, nessun ripiego */ }
        });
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
            res["GrailUserBubbleBrush"] = Freeze(0x26, 0x38, 0xBD, 0xF8);
            res["GrailUserBubbleBorderBrush"] = Freeze(0x55, 0x38, 0xBD, 0xF8);
            res["GrailSurfaceSubtleBrush"] = Freeze(0x14, 0xFF, 0xFF, 0xFF);
            res["GrailWarnTextBrush"] = Freeze(0xFB, 0xBF, 0x24);
            res["GrailPillBgBrush"] = Freeze(0x26, 0x94, 0xA3, 0xB8);
            res["GrailPillBorderBrush"] = Freeze(0x52, 0x94, 0xA3, 0xB8);
            res["GrailToggleTrackOffBrush"] = Freeze(0x33, 0x41, 0x55);
            res["GrailToggleTrackBorderBrush"] = Freeze(0x47, 0x55, 0x69);
            res["GrailDangerBrush"] = Freeze(0xF8, 0x71, 0x71);
            res["GrailDangerSoftBrush"] = Freeze(0x28, 0xEF, 0x44, 0x44);
            res["GrailDangerBorderBrush"] = Freeze(0x70, 0xEF, 0x44, 0x44);
            res["GrailDangerFillBrush"] = Freeze(0x66, 0xEF, 0x44, 0x44);
            res["GrailSidebarBackgroundBrush"] = Freeze(0xC2, 0x0B, 0x16, 0x27);
            res["GrailTopbarBackgroundBrush"] = Freeze(0xC8, 0x0B, 0x16, 0x27);
            res["GrailPopupBackgroundBrush"] = Freeze(0xF5, 0x0F, 0x1D, 0x33);
            res["GrailSlashMenuBackgroundBrush"] = Freeze(0x0F, 0x1D, 0x33);
            res["GrailSlashMenuBorderBrush"] = Freeze(0x94, 0xA3, 0xB8);
            res["GrailSlashMenuTextBrush"] = Freeze(0xF1, 0xF5, 0xF9);
            res["GrailSlashMenuSecondaryTextBrush"] = Freeze(0xCB, 0xD5, 0xE1);
            res["GrailSlashMenuAccentTextBrush"] = Freeze(0x7D, 0xD3, 0xFC);
            res["GrailSlashMenuHoverBrush"] = Freeze(0x1E, 0x29, 0x3B);
            res["GrailSlashMenuSelectedBrush"] = Freeze(0x1E, 0x3A, 0x5F);
            res["GrailSlashMenuSelectedBorderBrush"] = Freeze(0x38, 0xBD, 0xF8);
            res["GrailSlashMenuCategoryBrush"] = Freeze(0x33, 0x41, 0x55);
            res["GrailCardHighlightBgBrush"] = Freeze(0x26, 0x38, 0xBD, 0xF8);
            res["GrailCardHighlightBorderBrush"] = Freeze(0x60, 0x38, 0xBD, 0xF8);
            res["GrailSkeletonBaseColor"] = Color.FromArgb(0x2A, 0x94, 0xA3, 0xB8);
            res["GrailSkeletonHighlightColor"] = Color.FromArgb(0x5A, 0xCB, 0xD5, 0xE1);
        }
        else
        {
            res["GrailAccentBrush"] = Freeze(0x03, 0x69, 0xA1);
            res["GrailAccentSoftBrush"] = Freeze(0x1A, 0x03, 0x69, 0xA1);
            res["GrailUserBubbleBrush"] = Freeze(0x16, 0x03, 0x69, 0xA1);
            res["GrailUserBubbleBorderBrush"] = Freeze(0x3D, 0x03, 0x69, 0xA1);
            res["GrailSurfaceSubtleBrush"] = Freeze(0x0D, 0x0F, 0x17, 0x2A);
            res["GrailWarnTextBrush"] = Freeze(0xB4, 0x53, 0x09);
            res["GrailPillBgBrush"] = Freeze(0x1A, 0x64, 0x74, 0x8B);
            res["GrailPillBorderBrush"] = Freeze(0x44, 0x64, 0x74, 0x8B);
            res["GrailToggleTrackOffBrush"] = Freeze(0xCB, 0xD5, 0xE1);
            res["GrailToggleTrackBorderBrush"] = Freeze(0x94, 0xA3, 0xB8);
            res["GrailDangerBrush"] = Freeze(0xDC, 0x26, 0x26);
            res["GrailDangerSoftBrush"] = Freeze(0x1E, 0xDC, 0x26, 0x26);
            res["GrailDangerBorderBrush"] = Freeze(0x66, 0xDC, 0x26, 0x26);
            res["GrailDangerFillBrush"] = Freeze(0x55, 0xDC, 0x26, 0x26);
            res["GrailSidebarBackgroundBrush"] = Freeze(0xCC, 0xF1, 0xF6, 0xFB);
            res["GrailTopbarBackgroundBrush"] = Freeze(0xCC, 0xF1, 0xF6, 0xFB);
            res["GrailPopupBackgroundBrush"] = Freeze(0xFA, 0xFF, 0xFF, 0xFF);
            res["GrailSlashMenuBackgroundBrush"] = Freeze(0xFF, 0xFF, 0xFF);
            res["GrailSlashMenuBorderBrush"] = Freeze(0x64, 0x74, 0x8B);
            res["GrailSlashMenuTextBrush"] = Freeze(0x0F, 0x17, 0x2A);
            res["GrailSlashMenuSecondaryTextBrush"] = Freeze(0x33, 0x41, 0x55);
            res["GrailSlashMenuAccentTextBrush"] = Freeze(0x07, 0x59, 0x85);
            res["GrailSlashMenuHoverBrush"] = Freeze(0xE2, 0xE8, 0xF0);
            res["GrailSlashMenuSelectedBrush"] = Freeze(0xBF, 0xDB, 0xFE);
            res["GrailSlashMenuSelectedBorderBrush"] = Freeze(0x02, 0x84, 0xC7);
            res["GrailSlashMenuCategoryBrush"] = Freeze(0xE2, 0xE8, 0xF0);
            res["GrailCardHighlightBgBrush"] = Freeze(0x14, 0x03, 0x69, 0xA1);
            res["GrailCardHighlightBorderBrush"] = Freeze(0x4D, 0x03, 0x69, 0xA1);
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

    protected override void OnExit(ExitEventArgs e)
    {
        lock (SentryGate)
        {
            _sentryHandle?.Dispose();
            _sentryHandle = null;
            _sentryActive = false;
        }
        base.OnExit(e);
    }

    internal static void LogCrash(Exception? ex)
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grail");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"), $"[{DateTimeOffset.Now:O}] {ex}\n\n");
            if (ex is not null && IsCrashReportingActive)
            {
                SentrySdk.CaptureException(ex);
            }
        }
        catch { }
    }
}
