using System.Windows;
using System.Windows.Resources;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace Grail.App.Native;

/// <summary>
/// Manages the Windows system tray icon and context menu
/// (Open/Hide, Floating Widget toggle, Observer submenu, Online Backend status, Kill Switch, Exit).
/// </summary>
public sealed class TrayIconController : IDisposable
{
    private const string TrayIconPackUri = "pack://application:,,,/Assets/grail.ico";

    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly WinForms.ToolStripMenuItem _widgetItem;
    private readonly WinForms.ToolStripMenuItem _voiceItem;
    private readonly WinForms.ToolStripMenuItem _eyesItem;
    private readonly WinForms.ToolStripMenuItem _observerItem;
    private readonly WinForms.ToolStripMenuItem _killSwitchItem;
    private readonly WinForms.ToolStripMenuItem _onlineStatusItem;
    private readonly Drawing.Icon? _ownedIcon;

    private bool _isKillSwitchEngaged;
    private bool _isMicrophoneActive;
    private string? _voiceTooltipOverride;
    private string? _eyesTooltipOverride;
    private bool _isObserverEnabled = true;
    private string _onlineShortStatus = "Online ...";
    private bool _disposed;

    public TrayIconController(
        Action onToggleWindow,
        Action onToggleKillSwitch,
        Action onExit,
        Action? onToggleWidget = null,
        Action? onRunObserverNow = null,
        Action? onOpenObserverSettings = null,
        Action? onToggleVoice = null,
        Action? onToggleCopilotEyes = null)
    {
        _menu = new WinForms.ContextMenuStrip();

        var openItem = new WinForms.ToolStripMenuItem("Apri / Nascondi Grail (Ctrl+Alt+G)");
        openItem.Click += (_, _) => onToggleWindow();
        _menu.Items.Add(openItem);

        _widgetItem = new WinForms.ToolStripMenuItem("Mostra widget volante")
        {
            CheckOnClick = false,
            Visible = onToggleWidget is not null
        };
        if (onToggleWidget is not null)
        {
            _widgetItem.Click += (_, _) => onToggleWidget();
            _menu.Items.Add(_widgetItem);
        }

        _voiceItem = new WinForms.ToolStripMenuItem("Voce: avvia (Ctrl+Alt+V)")
        {
            Visible = onToggleVoice is not null
        };
        if (onToggleVoice is not null)
        {
            _voiceItem.Click += (_, _) => onToggleVoice();
            _menu.Items.Add(_voiceItem);
        }

        _eyesItem = new WinForms.ToolStripMenuItem("Occhi co-pilota: attiva")
        {
            Visible = onToggleCopilotEyes is not null
        };
        if (onToggleCopilotEyes is not null)
        {
            _eyesItem.Click += (_, _) => onToggleCopilotEyes();
            _menu.Items.Add(_eyesItem);
        }

        _menu.Items.Add(new WinForms.ToolStripSeparator());

        _observerItem = new WinForms.ToolStripMenuItem("Osservatore PC: attivo");
        var observerRunItem = new WinForms.ToolStripMenuItem("Controlla PC ora");
        observerRunItem.Click += (_, _) => onRunObserverNow?.Invoke();
        observerRunItem.Visible = onRunObserverNow is not null;

        var observerSettingsItem = new WinForms.ToolStripMenuItem("Impostazioni osservatore");
        observerSettingsItem.Click += (_, _) => onOpenObserverSettings?.Invoke();
        observerSettingsItem.Visible = onOpenObserverSettings is not null;

        if (onRunObserverNow is not null || onOpenObserverSettings is not null)
        {
            if (observerRunItem.Visible)
            {
                _observerItem.DropDownItems.Add(observerRunItem);
            }

            if (observerSettingsItem.Visible)
            {
                _observerItem.DropDownItems.Add(observerSettingsItem);
            }

            _menu.Items.Add(_observerItem);
        }

        _onlineStatusItem = new WinForms.ToolStripMenuItem("Backend online: controllo...")
        {
            Enabled = false
        };
        _menu.Items.Add(_onlineStatusItem);

        _killSwitchItem = new WinForms.ToolStripMenuItem("Stop emergenza (Ctrl+Alt+K)");
        _killSwitchItem.Click += (_, _) => onToggleKillSwitch();
        _menu.Items.Add(_killSwitchItem);

        _menu.Items.Add(new WinForms.ToolStripSeparator());

        var exitItem = new WinForms.ToolStripMenuItem("Esci");
        exitItem.Click += (_, _) => onExit();
        _menu.Items.Add(exitItem);

        _ownedIcon = TryLoadOfficialIcon();

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _ownedIcon ?? Drawing.SystemIcons.Application,
            Text = "Grail",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _notifyIcon.MouseClick += (_, args) =>
        {
            if (args.Button == WinForms.MouseButtons.Left)
            {
                onToggleWindow();
            }
        };

        RefreshTooltip();
    }

    public void UpdateWidgetState(bool isWidgetEnabled)
    {
        if (_disposed)
        {
            return;
        }

        _widgetItem.Text = isWidgetEnabled ? "Nascondi widget volante" : "Mostra widget volante";
    }

    public void UpdateObserverState(bool isEnabled)
    {
        if (_disposed)
        {
            return;
        }

        _isObserverEnabled = isEnabled;
        _observerItem.Text = isEnabled ? "Osservatore PC: attivo" : "Osservatore PC: spento";
        RefreshTooltip();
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

    public void UpdateVoiceReadyState(bool isMicrophoneActive, bool isVoiceActive, string? shortStatus)
    {
        if (_disposed)
        {
            return;
        }

        _isMicrophoneActive = isMicrophoneActive;
        _voiceTooltipOverride = isMicrophoneActive || isVoiceActive ? shortStatus : null;
        _voiceItem.Text = isVoiceActive ? "Voce: ferma (Ctrl+Alt+V)" : "Voce: avvia (Ctrl+Alt+V)";
        RefreshTooltip();
    }

    public void UpdateCopilotEyesState(bool isMonitoringEnabled, string? badgeText)
    {
        if (_disposed)
        {
            return;
        }

        _eyesTooltipOverride = isMonitoringEnabled && !string.IsNullOrWhiteSpace(badgeText) ? badgeText : null;
        _eyesItem.Text = isMonitoringEnabled ? "Occhi co-pilota: spegni" : "Occhi co-pilota: attiva";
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
            true => "Online OK",
            false => "Offline",
            _ => "Online ..."
        };
        RefreshTooltip();
    }

    /// <summary>
    /// Shows a native Windows tray notification (rendered as a Windows toast in Action Center on Windows 10/11).
    /// </summary>
    public void ShowBalloonNotification(string title, string message, bool isError = false, int timeoutMs = 6000)
    {
        if (_disposed || string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        string safeTitle = string.IsNullOrWhiteSpace(title) ? "Grail" : title.Trim();
        if (safeTitle.Length > 63)
        {
            safeTitle = safeTitle[..63];
        }

        string safeMessage = message.Trim();
        if (safeMessage.Length > 255)
        {
            safeMessage = safeMessage[..252] + "...";
        }

        WinForms.ToolTipIcon icon = isError ? WinForms.ToolTipIcon.Error : WinForms.ToolTipIcon.Warning;
        _notifyIcon.ShowBalloonTip(Math.Clamp(timeoutMs, 1000, 15000), safeTitle, safeMessage, icon);
    }

    private void RefreshTooltip()
    {
        string text;
        if (_isKillSwitchEngaged)
        {
            text = "Grail — BLOCCATO (Stop emergenza)";
        }
        else if (!string.IsNullOrWhiteSpace(_voiceTooltipOverride))
        {
            text = $"Grail — {_voiceTooltipOverride}";
        }
        else if (!string.IsNullOrWhiteSpace(_eyesTooltipOverride))
        {
            text = $"Grail — {_eyesTooltipOverride}";
        }
        else if (_isMicrophoneActive)
        {
            text = "Grail — MICROFONO ATTIVO";
        }
        else
        {
            string obs = _isObserverEnabled ? "Osservatore ON" : "Osservatore OFF";
            text = $"Grail — {obs} · {_onlineShortStatus}";
        }

        // Windows NotifyIcon.Text allows at most 63 characters.
        _notifyIcon.Text = text.Length <= 63 ? text : text[..63];
    }

    private static Drawing.Icon? TryLoadOfficialIcon()
    {
        try
        {
            StreamResourceInfo? resource = Application.GetResourceStream(new Uri(TrayIconPackUri, UriKind.Absolute));
            if (resource?.Stream is null)
            {
                return null;
            }

            using (resource.Stream)
            {
                Drawing.Size traySize = WinForms.SystemInformation.SmallIconSize;
                return new Drawing.Icon(resource.Stream, traySize);
            }
        }
        catch
        {
            return null;
        }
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
        _ownedIcon?.Dispose();
    }
}
