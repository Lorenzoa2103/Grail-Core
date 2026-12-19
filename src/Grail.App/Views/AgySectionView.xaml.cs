using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Grail.Core.Antigravity;
using Grail.Core.Config;
using Grail.Core.Policy;

namespace Grail.App.Views;

/// <summary>
/// Task 70 — scheda stato ponte Antigravity: installato/autenticato/ultima sessione,
/// stop sessione e configurazione. Niente prompt da qui e niente AGY in chat:
/// Muse coordina Antigravity da remoto via comandi tipizzati AgentLink/Tailscale.
/// </summary>
public partial class AgySectionView : UserControl
{
    private AntigravityBridgeService? _bridge;
    private KillSwitch? _killSwitch;
    private bool _executionEnabled = true;

    public event EventHandler? StatusChanged;
    public event EventHandler<string>? OpenGuidedSettingsRequested;

    public AgySectionView()
    {
        InitializeComponent();
    }

    public void Initialize(AntigravityBridgeService bridge, KillSwitch killSwitch)
    {
        if (_bridge is not null)
        {
            _bridge.StatusChanged -= Bridge_StatusChanged;
        }

        _bridge = bridge;
        _killSwitch = killSwitch;
        _bridge.StatusChanged += Bridge_StatusChanged;
        RefreshUiState();
    }

    public void SetExecutionEnabled(bool enabled)
    {
        _executionEnabled = enabled;
        RefreshBridgeStatus();
    }

    public void RefreshUiState()
    {
        if (_bridge is null)
        {
            return;
        }

        AntigravityCliSettings settings = _bridge.LoadSettings();
        AgyEnabledCheckBox.IsChecked = settings.Enabled;
        string exePath = settings.ExecutablePath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            exePath = GuidedSetupHelper.TryDetectAgyExecutable() ?? string.Empty;
        }

        AgyExecutableTextBox.Text = exePath;
        AgyTimeoutTextBox.Text = settings.DefaultTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        AgyChatWorkspaceTextBox.Text = settings.ChatDefaultWorkspace ?? string.Empty;
        AgyWorkspacesTextBox.Text = string.Join(Environment.NewLine, settings.EffectiveAllowedWorkspaces);

        FeatureStatusReport report = GuidedSetupHelper.EvaluateAgyStatus(_bridge);
        AgyStatusBanner.Visibility = report.State == FeatureHealthState.Active ? Visibility.Collapsed : Visibility.Visible;
        AgyBannerText.Text = $"{report.ShortStatusLabel}: {report.DetailedReason}";
        AgyStatusText.Text = settings.Enabled
            ? $"Ponte attivo • {settings.EffectiveAllowedWorkspaces.Count} cartelle autorizzate • tempo massimo predefinito {settings.DefaultTimeoutSeconds}s."
            : "Ponte disattivato: Muse non può coordinare Antigravity.";
        RefreshBridgeStatus();
    }

    private void Bridge_StatusChanged(object? sender, AntigravityBridgeStatus status) =>
        Dispatcher.BeginInvoke(RefreshBridgeStatus);

    private void RefreshBridgeStatus()
    {
        if (_bridge is null)
        {
            return;
        }

        AntigravityBridgeStatus status = _bridge.GetStatus();
        string installed = status.Installed
            ? $"agy installata ({status.ExecutableName})"
            : "agy non trovata";
        string session = status.State switch
        {
            AntigravityBridgeState.Running =>
                $"sessione in corso in {status.WorkspaceName ?? "workspace"} (conversation_id {status.ConversationId ?? "in arrivo"})",
            AntigravityBridgeState.Completed =>
                $"ultima sessione completata in {status.WorkspaceName ?? "workspace"} (conversation_id {status.ConversationId ?? "n/d"})",
            AntigravityBridgeState.Failed =>
                $"ultima sessione non riuscita: {status.LastError ?? status.LastErrorKind.ToString()}",
            AntigravityBridgeState.Stopped => "ultima sessione fermata",
            AntigravityBridgeState.TimedOut =>
                $"ultima sessione in timeout: {status.LastError ?? "nessuna risposta"}",
            _ => "nessuna sessione ancora in questa apertura di Grail"
        };
        BridgeStatusText.Text =
            $"Installazione: {installed}. Autenticazione: {status.AuthMessage} Sessione: {session}.";
        StopBridgeButton.IsEnabled = _executionEnabled &&
                                     status.IsRunning &&
                                     (_killSwitch is null || !_killSwitch.IsEngaged);
    }

    private void RefreshBridge_Click(object sender, RoutedEventArgs e) => RefreshUiState();

    private void StopBridge_Click(object sender, RoutedEventArgs e)
    {
        if (_bridge is null)
        {
            return;
        }

        bool stopped = _bridge.Stop();
        AgyStatusText.Text = stopped
            ? "Stop inviato: generazione Antigravity in chiusura."
            : "Nessuna sessione Antigravity in corso da fermare.";
        RefreshBridgeStatus();
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SaveAgyConfig_Click(object sender, RoutedEventArgs e)
    {
        if (_bridge is null)
        {
            return;
        }

        int timeout = int.TryParse(AgyTimeoutTextBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            ? parsed
            : AntigravityCliDefaults.DefaultTimeoutSeconds;

        string[] workspaces = AgyWorkspacesTextBox.Text
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        string defaultWorkspace = AgyChatWorkspaceTextBox.Text.Trim();
        if (!string.IsNullOrEmpty(defaultWorkspace) &&
            string.Equals(defaultWorkspace, AntigravityCliConfigStore.GetDefaultChatWorkspacePath(), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                defaultWorkspace = AntigravityBridgeService.EnsureDefaultWorkspace(defaultWorkspace);
            }
            catch
            {
                // Keep path as-is; guard will report if invalid.
            }
        }

        AntigravityCliSettings saved = _bridge.SaveSettings(new AntigravityCliSettings(
            Enabled: AgyEnabledCheckBox.IsChecked == true,
            ExecutablePath: AgyExecutableTextBox.Text.Trim(),
            AllowedWorkspaces: workspaces,
            DefaultTimeoutSeconds: timeout,
            ChatDefaultWorkspace: string.IsNullOrEmpty(defaultWorkspace) ? null : defaultWorkspace));

        RefreshUiState();
        AgyStatusText.Text = saved.Enabled
            ? $"Configurazione ponte salvata ({saved.EffectiveAllowedWorkspaces.Count} cartelle autorizzate, limite predefinito {saved.DefaultTimeoutSeconds}s)."
            : "Configurazione ponte salvata (ponte disattivato).";
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UseDefaultWorkspace_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string created = AntigravityBridgeService.EnsureDefaultWorkspace();
            AgyChatWorkspaceTextBox.Text = created;
            List<string> lines = AgyWorkspacesTextBox.Text
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
            if (!lines.Any(l => string.Equals(l, created, StringComparison.OrdinalIgnoreCase)))
            {
                lines.Add(created);
                AgyWorkspacesTextBox.Text = string.Join(Environment.NewLine, lines);
            }

            AgyStatusText.Text = $"Cartella predefinita ponte pronta: {created}. Premi 'Salva configurazione ponte' per confermare.";
        }
        catch (Exception ex)
        {
            AgyStatusText.Text = $"Impossibile creare la cartella predefinita del ponte: {ex.Message}";
        }
    }

    private void OpenGuidedAgy_Click(object sender, RoutedEventArgs e) =>
        OpenGuidedSettingsRequested?.Invoke(this, "agy");
}
