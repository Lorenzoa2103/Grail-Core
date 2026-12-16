using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace Grail.App.Native;

/// <summary>
/// Manages the Windows system tray icon and context menu (Open/Hide, Online Backend status, Kill Switch, Exit).
/// </summary>
public sealed class TrayIconController : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly WinForms.ToolStripMenuItem _killSwitchItem;
    private readonly WinForms.ToolStripMenuItem _onlineStatusItem;
    private bool _isKillSwitchEngaged;
    private bool _isMicrophoneActive;
    private string _onlineShortStatus = "Online: ...";
    private bool _disposed;

    public TrayIconController(
        Action onToggleWindow,
        Action onToggleKillSwitch,
        Action onExit)
    {
        _menu = new WinForms.ContextMenuStrip();

        var openItem = new WinForms.ToolStripMenuItem("Apri / Nascondi (Ctrl+Alt+G)");
        openItem.Click += (_, _) => onToggleWindow();

        _onlineStatusItem = new WinForms.ToolStripMenuItem("Backend online: controllo...")
        {
            Enabled = false
        };

        _killSwitchItem = new WinForms.ToolStripMenuItem("Stop emergenza (Ctrl+Alt+K)");
        _killSwitchItem.Click += (_, _) => onToggleKillSwitch();

        var exitItem = new WinForms.ToolStripMenuItem("Esci");
        exitItem.Click += (_, _) => onExit();

        _menu.Items.Add(openItem);
        _menu.Items.Add(_onlineStatusItem);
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
            ? "Ripristina Grail (Ctrl+Alt+K)"
            : "Stop emergenza (Ctrl+Alt+K)";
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

    public void UpdateOnlineBackendState(bool? isReachable)
    {
        if (_disposed)
        {
            return;
        }

        string label = isReachable switch
        {
            true => "raggiungibile",
            false => "non raggiungibile",
            _ => "controllo..."
        };

        _onlineStatusItem.Text = $"Backend online: {label}";
        _onlineShortStatus = isReachable switch
        {
            true => "Backend: OK",
            false => "Backend: offline",
            _ => "Backend: ..."
        };
        RefreshTooltip();
    }

    private void RefreshTooltip()
    {
        string text = _isKillSwitchEngaged
            ? "Grail — BLOCCATO (Stop emergenza)"
            : _isMicrophoneActive
                ? "Grail — MICROFONO ATTIVO"
                : $"Grail ({_onlineShortStatus})";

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
