using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Grail.Core.Antigravity;
using Grail.Core.Config;
using Grail.Core.Policy;

namespace Grail.App.Views;

public partial class AgySectionView : UserControl
{
    private AntigravityCliService? _antigravityCliService;
    private KillSwitch? _killSwitch;
    private string? _lastError;

    public event EventHandler? StatusChanged;
    public event EventHandler<string>? OpenGuidedSettingsRequested;
    public event EventHandler<(string SectionName, string ErrorMessage)>? SendErrorToChatRequested;

    public AgySectionView()
    {
        InitializeComponent();
    }

    public void Initialize(AntigravityCliService antigravityCliService, KillSwitch killSwitch)
    {
        _antigravityCliService = antigravityCliService;
        _killSwitch = killSwitch;
        RefreshUiState();
    }

    public void SetExecutionEnabled(bool enabled)
    {
        RunAgyTaskButton.IsEnabled = enabled && (_killSwitch is null || !_killSwitch.IsEngaged);
    }

    public void RefreshUiState()
    {
        if (_antigravityCliService is null)
        {
            return;
        }

        AntigravityCliSettings settings = _antigravityCliService.LoadSettings();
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

        FeatureStatusReport report = GuidedSetupHelper.EvaluateAgyStatus(_antigravityCliService);
        AgyStatusBanner.Visibility = report.State == FeatureHealthState.Active ? Visibility.Collapsed : Visibility.Visible;
        AgyBannerText.Text = $"{report.ShortStatusLabel}: {report.DetailedReason}";
        AgyStatusText.Text = settings.Enabled
            ? $"AGY attivo • {settings.EffectiveAllowedWorkspaces.Count} cartelle autorizzate • tempo massimo {settings.DefaultTimeoutSeconds}s."
            : "AGY disattivato.";
    }

    private void SaveAgyConfig_Click(object sender, RoutedEventArgs e)
    {
        if (_antigravityCliService is null)
        {
            return;
        }

        int timeout = int.TryParse(AgyTimeoutTextBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            ? parsed
            : AntigravityCliDefaults.DefaultTimeoutSeconds;

        string[] workspaces = AgyWorkspacesTextBox.Text
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        string chatWorkspace = AgyChatWorkspaceTextBox.Text.Trim();
        if (!string.IsNullOrEmpty(chatWorkspace) &&
            string.Equals(chatWorkspace, AntigravityCliConfigStore.GetDefaultChatWorkspacePath(), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                chatWorkspace = AntigravityCliService.EnsureDefaultChatWorkspace(chatWorkspace);
            }
            catch
            {
                // Keep path as-is; guard will report if invalid.
            }
        }

        AntigravityCliSettings saved = _antigravityCliService.SaveSettings(new AntigravityCliSettings(
            Enabled: AgyEnabledCheckBox.IsChecked == true,
            ExecutablePath: AgyExecutableTextBox.Text.Trim(),
            AllowedWorkspaces: workspaces,
            DefaultTimeoutSeconds: timeout,
            ChatDefaultWorkspace: string.IsNullOrEmpty(chatWorkspace) ? null : chatWorkspace));

        RefreshUiState();
        AgyStatusText.Text = saved.Enabled
            ? $"Configurazione salvata ({saved.EffectiveAllowedWorkspaces.Count} cartelle autorizzate, limite {saved.DefaultTimeoutSeconds}s)."
            : "Configurazione salvata (AGY disattivato).";
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private async void RunAgyTask_Click(object sender, RoutedEventArgs e)
    {
        if (_antigravityCliService is null)
        {
            return;
        }

        string prompt = AgyPromptTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(prompt))
        {
            AgyOutputTextBox.Text = "Scrivi prima una richiesta o una domanda per AGY.";
            return;
        }

        AntigravityCliSettings settings = _antigravityCliService.LoadSettings();
        string workspace = settings.EffectiveAllowedWorkspaces.FirstOrDefault()
            ?? settings.ChatDefaultWorkspace
            ?? string.Empty;
        string modeTag = (AgyModeComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "ask";
        AntigravityTaskMode mode = string.Equals(modeTag, "code", StringComparison.OrdinalIgnoreCase)
            ? AntigravityTaskMode.Code
            : AntigravityTaskMode.Ask;

        RunAgyTaskButton.IsEnabled = false;
        CancelAgyTaskButton.Content = "Annulla";
        CancelAgyTaskButton.IsEnabled = true;
        CancelAgyTaskButton.Visibility = Visibility.Visible;
        AgyResponseSkeleton.Caption = "In attesa della tua conferma prima di avviare AGY...";
        AgyResponseSkeleton.Visibility = Visibility.Visible;
        AgyOutputTextBox.Text = "In attesa della tua conferma prima di avviare AGY...";
        bool streamedAnyOutput = false;

        var progress = new Progress<AntigravityProgressUpdate>(update =>
        {
            AgyResponseSkeleton.Caption = update.Message;
            AgyStatusText.Text = update.Message;

            if (string.Equals(update.Phase, "starting", StringComparison.Ordinal))
            {
                streamedAnyOutput = false;
                AgyOutputTextBox.Text = update.Message + Environment.NewLine;
            }
            else if (!string.IsNullOrEmpty(update.OutputChunk))
            {
                if (!streamedAnyOutput)
                {
                    AgyOutputTextBox.Clear();
                    streamedAnyOutput = true;
                }

                AgyOutputTextBox.AppendText(update.OutputChunk);
                AgyOutputTextBox.ScrollToEnd();
            }
        });

        try
        {
            AntigravityCliResult result = await _antigravityCliService.RunTaskAsync(
                new AntigravityCliRequest(
                    Prompt: prompt,
                    WorkspacePath: workspace,
                    Mode: mode,
                    TriggerSource: "ui"),
                progress: progress);

            if (result.IsSuccess)
            {
                _lastError = null;
                SendErrorToChatButton.Visibility = Visibility.Collapsed;
                string preview = string.IsNullOrWhiteSpace(result.Output) ? "(nessuna risposta testuale)" : result.Output;
                AgyOutputTextBox.Text = $"Completato ({result.WorkspaceName}, {result.DurationMs} ms{(result.WasTruncated ? ", testo abbreviato" : string.Empty)}):\n{preview}";
                AgyStatusText.Text = $"Ultima esecuzione riuscita in {result.DurationMs} ms.";
            }
            else if (result.Outcome == AntigravityCliOutcome.CancelledByUser)
            {
                _lastError = null;
                SendErrorToChatButton.Visibility = Visibility.Collapsed;
                AgyOutputTextBox.Text = result.ErrorMessage ?? "Esecuzione AGY annullata dall'utente.";
                AgyStatusText.Text = "Esecuzione annullata.";
            }
            else
            {
                _lastError = result.ErrorMessage ?? $"Esecuzione AGY non riuscita ({result.Outcome}).";
                SendErrorToChatButton.Visibility = Visibility.Visible;
                AgyOutputTextBox.Text = $"Non eseguito: {_lastError}";
                AgyStatusText.Text = $"Ultima esecuzione non riuscita ({result.Outcome}).";
            }
        }
        finally
        {
            CancelAgyTaskButton.Visibility = Visibility.Collapsed;
            AgyResponseSkeleton.Visibility = Visibility.Collapsed;
            RunAgyTaskButton.IsEnabled = _killSwitch is null || !_killSwitch.IsEngaged;
        }
    }

    private void CancelAgyTask_Click(object sender, RoutedEventArgs e)
    {
        if (_antigravityCliService is null)
        {
            return;
        }

        CancelAgyTaskButton.IsEnabled = false;
        CancelAgyTaskButton.Content = "Annullamento...";
        AgyResponseSkeleton.Caption = "Annullamento di AGY in corso...";
        AgyStatusText.Text = "Annullamento di AGY in corso...";
        _antigravityCliService.CancelActiveRun();
    }

    private void UseDefaultChatWorkspace_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string created = AntigravityCliService.EnsureDefaultChatWorkspace();
            AgyChatWorkspaceTextBox.Text = created;
            List<string> lines = AgyWorkspacesTextBox.Text
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
            if (!lines.Any(l => string.Equals(l, created, StringComparison.OrdinalIgnoreCase)))
            {
                lines.Add(created);
                AgyWorkspacesTextBox.Text = string.Join(Environment.NewLine, lines);
            }

            AgyStatusText.Text = $"Cartella chat dedicata pronta: {created}. Premi 'Salva configurazione AGY' per confermare.";
        }
        catch (Exception ex)
        {
            AgyStatusText.Text = $"Impossibile creare la cartella chat dedicata: {ex.Message}";
        }
    }

    private void OpenGuidedAgy_Click(object sender, RoutedEventArgs e) =>
        OpenGuidedSettingsRequested?.Invoke(this, "agy");

    private void SendErrorToChat_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_lastError))
        {
            SendErrorToChatRequested?.Invoke(this, ("AGY CLI", _lastError));
        }
    }
}

