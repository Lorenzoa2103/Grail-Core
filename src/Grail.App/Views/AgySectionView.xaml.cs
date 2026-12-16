using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Grail.Core.Antigravity;
using Grail.Core.Policy;

namespace Grail.App.Views;

public partial class AgySectionView : UserControl
{
    private AntigravityCliService? _antigravityCliService;
    private KillSwitch? _killSwitch;

    public event EventHandler? StatusChanged;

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
        AgyExecutableTextBox.Text = settings.ExecutablePath;
        AgyTimeoutTextBox.Text = settings.DefaultTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        AgyWorkspacesTextBox.Text = string.Join(Environment.NewLine, settings.EffectiveAllowedWorkspaces);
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

        AntigravityCliSettings saved = _antigravityCliService.SaveSettings(new AntigravityCliSettings(
            Enabled: AgyEnabledCheckBox.IsChecked == true,
            ExecutablePath: AgyExecutableTextBox.Text.Trim(),
            AllowedWorkspaces: workspaces,
            DefaultTimeoutSeconds: timeout));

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
        string workspace = settings.EffectiveAllowedWorkspaces.FirstOrDefault() ?? string.Empty;
        string modeTag = (AgyModeComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "code";
        AntigravityTaskMode mode = string.Equals(modeTag, "ask", StringComparison.OrdinalIgnoreCase)
            ? AntigravityTaskMode.Ask
            : AntigravityTaskMode.Code;

        RunAgyTaskButton.IsEnabled = false;
        AgyOutputTextBox.Text = "In attesa della tua conferma prima di avviare AGY...";
        try
        {
            AntigravityCliResult result = await _antigravityCliService.RunTaskAsync(
                new AntigravityCliRequest(
                    Prompt: prompt,
                    WorkspacePath: workspace,
                    Mode: mode,
                    TriggerSource: "ui"));

            if (result.IsSuccess)
            {
                string preview = string.IsNullOrWhiteSpace(result.Output) ? "(nessuna risposta testuale)" : result.Output;
                AgyOutputTextBox.Text = $"Completato ({result.WorkspaceName}, {result.DurationMs} ms{(result.WasTruncated ? ", testo abbreviato" : string.Empty)}):\n{preview}";
                AgyStatusText.Text = $"Ultima esecuzione riuscita in {result.DurationMs} ms.";
            }
            else
            {
                AgyOutputTextBox.Text = $"Non eseguito: {result.ErrorMessage}";
                AgyStatusText.Text = $"Ultima esecuzione non riuscita ({result.Outcome}).";
            }
        }
        finally
        {
            RunAgyTaskButton.IsEnabled = _killSwitch is null || !_killSwitch.IsEngaged;
        }
    }
}

