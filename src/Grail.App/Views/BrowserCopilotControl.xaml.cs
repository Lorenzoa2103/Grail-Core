using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Grail.Core.BrowserCopilot;

namespace Grail.App.Views;

public partial class BrowserCopilotControl : UserControl
{
    private BrowserCopilotService? _service;

    public event EventHandler? SettingsChanged;

    public BrowserCopilotControl()
    {
        InitializeComponent();
    }

    public void Initialize(BrowserCopilotService? service)
    {
        if (_service is not null)
        {
            _service.StatusChanged -= OnServiceStatusChanged;
            _service.TimelineChanged -= OnServiceTimelineChanged;
        }

        _service = service;
        if (_service is not null)
        {
            _service.StatusChanged += OnServiceStatusChanged;
            _service.TimelineChanged += OnServiceTimelineChanged;
            RefreshUi();
        }
    }

    public void UpdateSnapshot(BrowserCopilotStatusSnapshot snapshot) => ApplyStatus(snapshot);

    public void RefreshUi()
    {
        if (_service is null)
        {
            return;
        }

        BrowserCopilotSettings settings = _service.GetSettings();
        DownloadFolderBox.Text = settings.AuthorizedDownloadFolder ?? string.Empty;
        BrowserProfileBox.Text = settings.BrowserProfileDirName ?? string.Empty;

        ApplyStatus(_service.GetStatusSnapshot());
        ApplyTimeline(_service.GetTimeline());
    }

    private void OnServiceStatusChanged(object? sender, BrowserCopilotStatusSnapshot snapshot) =>
        Dispatcher.BeginInvoke(() => ApplyStatus(snapshot));

    private void OnServiceTimelineChanged(object? sender, IReadOnlyList<BrowserActionTimelineEntry> timeline) =>
        Dispatcher.BeginInvoke(() => ApplyTimeline(timeline));

    private void ApplyStatus(BrowserCopilotStatusSnapshot snapshot)
    {
        BrowserEnvironmentStatus env = snapshot.Environment;

        HonestStatusText.Text = snapshot.ConnectionState is BrowserCopilotConnectionState.Connected or BrowserCopilotConnectionState.PausedPrivacy
            ? snapshot.StatusMessage
            : env.HonestStatusSummary;

        NodeStatusText.Text = env.NodeInstalled
            ? $"Installato ({env.NodeVersion ?? "trovato"})"
            : "Non installato (richiesto)";

        PlaywrightStatusText.Text = env.PlaywrightMcpInstalled
            ? $"Installato (v{env.PlaywrightMcpVersion ?? "ufficiale"})"
            : "Non ancora installato";

        ExtensionStatusText.Text = env.ExtensionInstalled
            ? $"Rilevata ({string.Join(", ", env.DetectedBrowsers)})"
            : "Non rilevata su Chrome/Edge";

        ExtensionTokenStateText.Text = snapshot.HasSavedExtensionToken
            ? "Token già salvato in Grail (cifrato, non mostrato): Collega al browser lo riusa da solo, senza richiederlo. Incollane uno nuovo solo per sostituirlo."
            : "Nessun token salvato: al primo Collega al browser Grail te lo chiede una volta, poi lo salva cifrato e lo riusa da solo.";
        RemoveExtensionTokenButton.IsEnabled = snapshot.HasSavedExtensionToken;
        SaveExtensionTokenButton.Content = snapshot.HasSavedExtensionToken ? "Sostituisci token e collega" : "Salva token e collega";

        OpenNodeDownloadButton.Visibility = env.NodeInstalled ? Visibility.Collapsed : Visibility.Visible;
        InstallPlaywrightButton.Visibility = env.NodeInstalled && !env.PlaywrightMcpInstalled ? Visibility.Visible : Visibility.Collapsed;

        bool connected = snapshot.ConnectionState is BrowserCopilotConnectionState.Connected or BrowserCopilotConnectionState.PausedPrivacy;
        ConnectButton.IsEnabled = !connected && snapshot.ConnectionState != BrowserCopilotConnectionState.Connecting && snapshot.ConnectionState != BrowserCopilotConnectionState.BlockedByKillSwitch;
        DisconnectButton.IsEnabled = connected || snapshot.ConnectionState == BrowserCopilotConnectionState.Connecting;
        StopActionButton.IsEnabled = snapshot.IsActionRunning;

        ReadPageButton.IsEnabled = connected;
        PreparePlanButton.IsEnabled = connected;
        BackButton.IsEnabled = connected;
        NewTabButton.IsEnabled = connected;

        ConnectionBadgeText.Text = snapshot.BadgeText;
        switch (snapshot.ConnectionState)
        {
            case BrowserCopilotConnectionState.Connected:
                ConnectionBadge.Background = UiStatusPalette.GreenBg;
                ConnectionBadge.BorderBrush = UiStatusPalette.GreenBorder;
                ConnectionDot.Fill = UiStatusPalette.GreenDot;
                ConnectionBadgeText.Foreground = UiStatusPalette.GreenText;
                break;
            case BrowserCopilotConnectionState.PausedPrivacy:
            case BrowserCopilotConnectionState.Connecting:
                ConnectionBadge.Background = UiStatusPalette.AmberBg;
                ConnectionBadge.BorderBrush = UiStatusPalette.AmberBorder;
                ConnectionDot.Fill = UiStatusPalette.AmberDot;
                ConnectionBadgeText.Foreground = UiStatusPalette.AmberText;
                break;
            case BrowserCopilotConnectionState.BlockedByKillSwitch:
            case BrowserCopilotConnectionState.Error:
                ConnectionBadge.Background = UiStatusPalette.RedBg;
                ConnectionBadge.BorderBrush = UiStatusPalette.RedBorder;
                ConnectionDot.Fill = UiStatusPalette.RedDot;
                ConnectionBadgeText.Foreground = UiStatusPalette.RedText;
                break;
            default:
                ConnectionBadge.Background = UiStatusPalette.GrayBg;
                ConnectionBadge.BorderBrush = UiStatusPalette.GrayBorder;
                ConnectionDot.Fill = UiStatusPalette.GrayDot;
                ConnectionBadgeText.Foreground = UiStatusPalette.GrayText;
                break;
        }
    }

    private void ApplyTimeline(IReadOnlyList<BrowserActionTimelineEntry> timeline)
    {
        TimelineEmptyText.Visibility = timeline.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TimelineItemsControl.ItemsSource = timeline.Select(e => new TimelineDisplayItem(
            TitleLine: $"{e.TimestampUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)} · {e.Label}",
            Summary: e.Summary,
            StatusLabel: FormatStatusLabel(e.Status),
            StatusBrush: ResolveStatusBrush(e.Status))).ToList();
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        // Task 67: ask the token once, only when none is saved yet.
        if (!_service.HasSavedExtensionToken && string.IsNullOrWhiteSpace(ExtensionTokenBox.Password))
        {
            FeedbackText.Text = "Prima volta: incolla qui sotto il token dell'estensione Playwright MCP Bridge (icona in Chrome, profilo giusto), poi premi Salva token e collega. Verrà salvato cifrato e non te lo richiederò più.";
            ExtensionTokenBox.Focus();
            return;
        }
        if (!string.IsNullOrWhiteSpace(ExtensionTokenBox.Password))
        {
            BrowserActionResult saved = _service.SaveExtensionToken(ExtensionTokenBox.Password);
            ExtensionTokenBox.Clear();
            if (!saved.IsSuccess)
            {
                FeedbackText.Text = saved.Message;
                return;
            }
        }
        FeedbackText.Text = "Collegamento a Playwright MCP ufficiale in corso…";
        BrowserActionResult res = await _service.ConnectAsync();

        if (!res.IsSuccess && res.Outcome == BrowserCopilotOutcome.NotReady && _service.InspectEnvironment().ReadinessState == BrowserCopilotReadinessState.MissingExtension)
        {
            // Task 71: niente sì/no, riprova da solo (profilo/browser diverso da quelli standard).
            res = await _service.ConnectAsync(allowUnverifiedExtension: true);
        }

        if (!res.IsSuccess && res.Outcome == BrowserCopilotOutcome.MissingExtensionToken)
            ExtensionTokenBox.Focus();
        FeedbackText.Text = res.Message;
        RefreshUi();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SaveExtensionToken_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        if (string.IsNullOrWhiteSpace(ExtensionTokenBox.Password))
        {
            FeedbackText.Text = _service.HasSavedExtensionToken
                ? "Token già salvato: premi Collega al browser, oppure incolla un nuovo token per sostituirlo."
                : "Incolla prima il token copiato dall'estensione Playwright MCP Bridge in Chrome.";
            ExtensionTokenBox.Focus();
            return;
        }
        BrowserActionResult saved = _service.SaveExtensionToken(ExtensionTokenBox.Password);
        ExtensionTokenBox.Clear();
        FeedbackText.Text = saved.Message;
        RefreshUi();
        if (saved.IsSuccess)
            Connect_Click(sender, e);
    }

    private void RemoveExtensionToken_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        BrowserActionResult removed = _service.RemoveExtensionToken();
        ExtensionTokenBox.Clear();
        FeedbackText.Text = removed.Message;
        RefreshUi();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private async void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        await _service.DisconnectAsync(manual: true);
        FeedbackText.Text = "Disconnesso subito dal browser. Le tue schede sono rimaste aperte.";
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private async void InstallPlaywright_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        InstallPlaywrightButton.IsEnabled = false;
        FeedbackText.Text = "Installazione del pacchetto ufficiale Microsoft @playwright/mcp in corso…";
        try
        {
            BrowserInstallResult res = await _service.InstallPlaywrightMcpAsync();
            FeedbackText.Text = res.Message;
            RefreshUi();
        }
        finally
        {
            InstallPlaywrightButton.IsEnabled = true;
        }
    }

    private void OpenExtensionStore_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        _service.TryOpenOfficialExtensionStore(out string msg);
        FeedbackText.Text = msg;
    }

    private void OpenNodeDownload_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        _service.TryOpenOfficialNodeDownload(out string msg);
        FeedbackText.Text = msg;
    }

    private void RefreshStatus_Click(object sender, RoutedEventArgs e)
    {
        RefreshUi();
        FeedbackText.Text = "Stato aggiornato.";
    }

    private void SavePreferences_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        BrowserCopilotSettings current = _service.GetSettings();
        _service.SaveSettings(current with
        {
            AuthorizedDownloadFolder = DownloadFolderBox.Text,
            BrowserProfileDirName = BrowserProfileBox.Text
        });
        FeedbackText.Text = "Preferenze salvate. Se il browser è già collegato, disconnetti e ricollega per applicare la nuova cartella download o profilo.";
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private async void ReadPage_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        FeedbackText.Text = "Lettura pagina in corso…";
        BrowserActionResult res = await _service.ReadActivePageAsync();
        ActivePageSummaryText.Text = res.Message;
        FeedbackText.Text = res.IsSuccess ? "Pagina letta." : res.Message;
    }

    private async void PreparePlan_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        // Task 71: prepara ed esegue subito, nessuna anteprima bloccante.
        FeedbackText.Text = "Compilazione campi sicuri in corso…";
        BrowserActionResult res = await _service.PrepareFormFillPlanAsync();
        ActivePageSummaryText.Text = res.Snapshot?.SafeSummaryText ?? res.Message;
        if (res.IsSuccess && res.Plan is not null)
        {
            BrowserActionResult exec = await _service.ExecuteFormFillPlanAsync(res.Plan.PlanId);
            FeedbackText.Text = exec.Message;
        }
        else
        {
            FeedbackText.Text = res.Message;
        }
    }

    private async void NavigateBack_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        BrowserActionResult res = await _service.NavigateBackAsync();
        FeedbackText.Text = res.Message;
    }

    private async void NewTab_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        BrowserActionResult res = await _service.ManageTabsAsync("new");
        FeedbackText.Text = res.Message;
    }

    private void StopAction_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        bool stopped = _service.CancelActiveAction();
        FeedbackText.Text = stopped ? "Azione browser fermata." : "Nessuna azione in corso.";
    }

    private static string FormatStatusLabel(BrowserActionStatus status) =>
        status switch
        {
            BrowserActionStatus.Running => "In corso",
            BrowserActionStatus.Completed => "Completata",
            BrowserActionStatus.BlockedPrivacy => "Pausa privacy",
            BrowserActionStatus.BlockedCaptcha => "Bloccata (CAPTCHA)",
            BrowserActionStatus.BlockedByPolicy => "Bloccata",
            BrowserActionStatus.StoppedByUser => "Fermata",
            BrowserActionStatus.BlockedKillSwitch => "Stop emergenza",
            BrowserActionStatus.Failed => "Errore",
            _ => "In attesa"
        };

    private static Brush ResolveStatusBrush(BrowserActionStatus status) =>
        status switch
        {
            BrowserActionStatus.Completed => UiStatusPalette.GreenText,
            BrowserActionStatus.BlockedPrivacy or BrowserActionStatus.Running => UiStatusPalette.AmberText,
            BrowserActionStatus.Failed or BrowserActionStatus.BlockedKillSwitch or BrowserActionStatus.BlockedCaptcha => UiStatusPalette.RedText,
            _ => UiStatusPalette.GrayText
        };

    private sealed record TimelineDisplayItem(
        string TitleLine,
        string Summary,
        string StatusLabel,
        Brush StatusBrush);
}
