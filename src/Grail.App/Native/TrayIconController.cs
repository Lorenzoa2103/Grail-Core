using Grail.Core.Background;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace Grail.App.Native;

/// <summary>
/// Manages the Windows system tray icon and context menu (Open/Hide, Kill Switch, Background status, Exit).
/// </summary>
public sealed class TrayIconController : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly WinForms.ToolStripMenuItem _killSwitchItem;
    private readonly WinForms.ToolStripMenuItem _servicesStatusItem;
    private bool _isKillSwitchEngaged;
    private bool _isMicrophoneActive;
    private string _servicesShortStatus = "BG: OFF";
    private bool _disposed;

    public TrayIconController(
        Action onToggleWindow,
        Action onToggleKillSwitch,
        Action onExit)
    {
        _menu = new WinForms.ContextMenuStrip();

        var openItem = new WinForms.ToolStripMenuItem("Apri / Nascondi (Ctrl+Alt+G)");
        openItem.Click += (_, _) => onToggleWindow();

        _servicesStatusItem = new WinForms.ToolStripMenuItem("Servizi: Backend OFF | Frontend OFF")
        {
            Enabled = false
        };

        _killSwitchItem = new WinForms.ToolStripMenuItem("Kill Switch (STOP) (Ctrl+Alt+K)");
        _killSwitchItem.Click += (_, _) => onToggleKillSwitch();

        var exitItem = new WinForms.ToolStripMenuItem("Esci");
        exitItem.Click += (_, _) => onExit();

        _menu.Items.Add(openItem);
        _menu.Items.Add(_servicesStatusItem);
        _menu.Items.Add(_killSwitchItem);
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = Drawing.SystemIcons.Application,
            Text = "Grail",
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

        _isKillSwitchEngaged = isEngaged;
        _killSwitchItem.Text = isEngaged
            ? "Ripristina Agente (Ctrl+Alt+K)"
            : "Kill Switch (STOP) (Ctrl+Alt+K)";
        RefreshTooltip();
    }

    public void UpdateMicrophoneState(bool isMicrophoneActive)
    {
        if (_disposed)
        {
            return;
        }

        _isMicrophoneActive = isMicrophoneActive;
        RefreshTooltip();
    }

    public void UpdateBackgroundServicesState(BackgroundSupervisorSnapshot snapshot)
    {
        if (_disposed || snapshot is null)
        {
            return;
        }

        string backendLabel = FormatShortState(snapshot.Backend.State);
        string frontendLabel = FormatShortState(snapshot.Frontend.State);
        _servicesStatusItem.Text = $"Servizi: Backend {backendLabel} (:{snapshot.Backend.Port}) | Frontend {frontendLabel} (:{snapshot.Frontend.Port})";
        _servicesShortStatus = $"BE:{backendLabel} FE:{frontendLabel}";
        RefreshTooltip();
    }

    private static string FormatShortState(BackgroundServiceState state) => state switch
    {
        BackgroundServiceState.Running => "ON",
        BackgroundServiceState.Starting => "...",
        BackgroundServiceState.Restarting => "RIAVVIO",
        BackgroundServiceState.Crashed => "CRASH",
        BackgroundServiceState.StoppedByKillSwitch => "STOP",
        _ => "OFF"
    };

    private void RefreshTooltip()
    {
        string text = _isKillSwitchEngaged
            ? "Grail — BLOCCATO (Kill Switch)"
            : _isMicrophoneActive
                ? "Grail — MICROFONO ATTIVO"
                : $"Grail ({_servicesShortStatus})";

        // Windows NotifyIcon.Text allows at most 63 characters.
        _notifyIcon.Text = text.Length <= 63 ? text : text[..63];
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
