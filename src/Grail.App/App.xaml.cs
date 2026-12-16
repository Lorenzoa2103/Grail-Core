using System.Windows;
using System.Windows.Interop;
using Grail.Tools.System;

namespace Grail.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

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
}
