using System.Diagnostics;
using System.Windows;
using Grail.Core.Config;
using Grail.Core.Integrations;
using Wpf.Ui.Controls;

namespace Grail.App.Views;

public partial class FirstRunWizardWindow : FluentWindow
{
    private readonly GeminiApiKeyStore _geminiKeyStore;
    private readonly GroqApiKeyStore _groqKeyStore;
    private readonly OllamaService _ollamaService;
    private readonly FirstRunConfigStore _firstRunStore;
    private int _step = 1;

    public bool ShouldOpenDependencies { get; private set; }
    public bool SettingsUpdated { get; private set; }

    public FirstRunWizardWindow(
        GeminiApiKeyStore geminiKeyStore,
        GroqApiKeyStore groqKeyStore,
        OllamaService ollamaService,
        FirstRunConfigStore firstRunStore)
    {
        InitializeComponent();
        _geminiKeyStore = geminiKeyStore;
        _groqKeyStore = groqKeyStore;
        _ollamaService = ollamaService;
        _firstRunStore = firstRunStore;

        string rec = OllamaService.RecommendModelForRamGb(OllamaService.GetTotalRamGb());
        WizardOllamaHintText.Text = $"Installa Ollama e {rec} (consigliato per la tua RAM) senza API key.";
        WizardSentryToggle.IsChecked = App.CrashReportingStore.Load().Enabled;
        UpdateStepUi();
    }

    private void UpdateStepUi()
    {
        StepIndicatorText.Text = $"Passo {_step} di 4";
        Step1Panel.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Step3Panel.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        Step4Panel.Visibility = _step == 4 ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Visibility = _step > 1 ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Content = _step == 4 ? "Inizia a usare Grail" : "Avanti";
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_step > 1)
        {
            _step--;
            UpdateStepUi();
        }
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_step == 2)
        {
            SaveWizardKeysIfEntered();
        }

        if (_step < 4)
        {
            _step++;
            UpdateStepUi();
            return;
        }

        CrashReportingSettings curSentry = App.CrashReportingStore.Load();
        bool sentryOn = WizardSentryToggle.IsChecked == true;
        if (curSentry.Enabled != sentryOn)
        {
            App.CrashReportingStore.Save(curSentry with { Enabled = sentryOn });
            App.RefreshCrashReporting();
            SettingsUpdated = true;
        }

        ShouldOpenDependencies = WizardOpenDepsCheck.IsChecked == true;
        MarkCompleted();
        DialogResult = true;
        Close();
    }

    private void Skip_Click(object sender, RoutedEventArgs e)
    {
        MarkCompleted();
        DialogResult = false;
        Close();
    }

    private void SaveWizardKeysIfEntered()
    {
        string gem = WizardGeminiKeyBox.Password.Trim();
        if (!string.IsNullOrWhiteSpace(gem))
        {
            _geminiKeyStore.SaveToDpapi(gem);
            WizardGeminiKeyBox.Clear();
            SettingsUpdated = true;
        }

        string groq = WizardGroqKeyBox.Password.Trim();
        if (!string.IsNullOrWhiteSpace(groq))
        {
            _groqKeyStore.SaveToDpapi(groq);
            WizardGroqKeyBox.Clear();
            SettingsUpdated = true;
        }
    }

    private void MarkCompleted()
    {
        FirstRunState cur = _firstRunStore.Load();
        _firstRunStore.Save(cur with { Completed = true, CompletedUtc = DateTimeOffset.UtcNow });
    }

    private async void InstallOllama_Click(object sender, RoutedEventArgs e)
    {
        WizardOllamaButton.IsEnabled = false;
        try
        {
            var progress = new Progress<string>(m => Dispatcher.Invoke(() => WizardAiFeedbackText.Text = m));
            OllamaOperationResult res = await _ollamaService.DownloadAndAddAsync(progress: progress);
            WizardAiFeedbackText.Text = res.Message;
            if (res.IsSuccess) SettingsUpdated = true;
        }
        finally
        {
            WizardOllamaButton.IsEnabled = true;
        }
    }

    private void OpenGemini_Click(object sender, RoutedEventArgs e) => OpenUrl(GuidedSetupHelper.GoogleAiStudioApiKeyUrl);
    private void OpenGroq_Click(object sender, RoutedEventArgs e) => OpenUrl(GuidedSetupHelper.GroqConsoleKeysUrl);

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); } catch { }
    }
}
