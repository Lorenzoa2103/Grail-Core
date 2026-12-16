using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace GeminiForWindows.App.Native;

/// <summary>
/// Manages the Windows system tray icon and context menu (Open/Hide, Kill Switch, Exit).
/// </summary>
public sealed class TrayIconController : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly WinForms.ToolStripMenuItem _killSwitchItem;
    private bool _disposed;

    public TrayIconController(
        Action onToggleWindow,
        Action onToggleKillSwitch,
        Action onExit)
    {
        _menu = new WinForms.ContextMenuStrip();

        var openItem = new WinForms.ToolStripMenuItem("Apri / Nascondi (Ctrl+Alt+G)");
        openItem.Click += (_, _) => onToggleWindow();

        _killSwitchItem = new WinForms.ToolStripMenuItem("Kill Switch (STOP) (Ctrl+Alt+K)");
        _killSwitchItem.Click += (_, _) => onToggleKillSwitch();

        var exitItem = new WinForms.ToolStripMenuItem("Esci");
        exitItem.Click += (_, _) => onExit();

        _menu.Items.Add(openItem);
        _menu.Items.Add(_killSwitchItem);
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = Drawing.SystemIcons.Application,
            Text = "GeminiForWindows",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => onToggleWindow();
    }

    public void UpdateKillSwitchState(bool isEngaged)
    {
        if (_disposed)
        {
            return;
        }

        _killSwitchItem.Text = isEngaged
            ? "Ripristina Agente (Ctrl+Alt+K)"
            : "Kill Switch (STOP) (Ctrl+Alt+K)";
        _notifyIcon.Text = isEngaged
            ? "GeminiForWindows — BLOCCATO (Kill Switch)"
            : "GeminiForWindows";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
    }
}

