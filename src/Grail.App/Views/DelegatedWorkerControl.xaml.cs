using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Grail.Core.DelegatedWorker;
using Grail.Core.Tools;

namespace Grail.App.Views;

public partial class DelegatedWorkerControl : UserControl
{
    private DelegatedWorkerService? _service;
    private bool _isSyncingUi;

    public event EventHandler? SettingsChanged;

    public DelegatedWorkerControl()
    {
        InitializeComponent();
        LoadExamples();
    }

    public void Initialize(DelegatedWorkerService? service)
    {
        if (_service is not null)
        {
            _service.StatusChanged -= OnServiceStatusChanged;
        }

        _service = service;
        if (_service is not null)
        {
            _service.StatusChanged += OnServiceStatusChanged;
        }

        RefreshUi();
    }

    public void RefreshUi()
    {
        if (_service is null)
        {
            return;
        }

        ApplySettings(_service.Settings);
        ApplySnapshot(_service.GetCachedStatus());
        _ = RefreshStatusInternalAsync(probeHealth: true);
    }

    private void OnServiceStatusChanged(object? sender, DelegatedWorkerStatusSnapshot snapshot) =>
        Dispatcher.BeginInvoke(() => ApplySnapshot(snapshot));

    private void ApplySettings(DelegatedWorkerSettings settings)
    {
        _isSyncingUi = true;
        try
        {
            EnabledToggle.IsChecked = settings.Enabled;
            EngineN8nRadio.IsChecked = settings.ActiveEngine == DelegatedWorkerEngine.N8nLocal;
            EngineZapierRadio.IsChecked = settings.ActiveEngine == DelegatedWorkerEngine.ZapierCloud;
            AutoStartN8nToggle.IsChecked = settings.AutoStartN8n;
            N8nPortBox.Text = settings.N8nPort.ToString(CultureInfo.InvariantCulture);

            bool isN8n = settings.ActiveEngine == DelegatedWorkerEngine.N8nLocal;
            N8nPanel.Visibility = isN8n ? Visibility.Visible : Visibility.Collapsed;
            ZapierPanel.Visibility = isN8n ? Visibility.Collapsed : Visibility.Visible;
            NewN8nPathPanel.Visibility = isN8n ? Visibility.Visible : Visibility.Collapsed;
            NewZapierUrlPanel.Visibility = isN8n ? Visibility.Collapsed : Visibility.Visible;

            BindWorkflows(settings);
        }
        finally
        {
            _isSyncingUi = false;
        }
    }

    private void ApplySnapshot(DelegatedWorkerStatusSnapshot snapshot)
    {
        StatusBadgeText.Text = snapshot.BadgeText;
        HonestStatusText.Text = snapshot.HonestSummary;

        (string dotHex, string bgHex, string borderHex) = snapshot.ReadinessState switch
        {
            DelegatedWorkerReadinessState.N8nReady or DelegatedWorkerReadinessState.ZapierReady => ("#10B981", "#2010B981", "#6610B981"),
            DelegatedWorkerReadinessState.BlockedByKillSwitch or DelegatedWorkerReadinessState.Error => ("#EF4444", "#20EF4444", "#66EF4444"),
            DelegatedWorkerReadinessState.MissingNode or DelegatedWorkerReadinessState.MissingN8n or DelegatedWorkerReadinessState.ZapierNoWorkflows => ("#F59E0B", "#20F59E0B", "#66F59E0B"),
            _ => ("#64748B", "#2094A3B8", "#4D94A3B8")
        };

        StatusDot.Fill = BrushFromHex(dotHex);
        StatusBadge.Background = BrushFromHex(bgHex);
        StatusBadge.BorderBrush = BrushFromHex(borderHex);

        N8nEnvironmentStatus env = snapshot.N8nStatus;
        NodeStatusText.Text = env.NodeInstalled
            ? $"Presente ({env.NodeVersion ?? "OK"})"
            : "Non installato";
        N8nInstallStatusText.Text = env.N8nInstalled
            ? $"Presente ({env.N8nVersion ?? "OK"}, {env.InstallSource})"
            : "Non installato";
        N8nHealthStatusText.Text = env.IsHealthy
            ? $"Attivo su {env.BaseUrl}"
            : env.IsManagedProcessRunning
                ? "Avviato, in attesa di risposta…"
                : "Spento / non raggiungibile";

        InstallNodeButton.Visibility = env.NodeInstalled ? Visibility.Collapsed : Visibility.Visible;
        InstallN8nButton.IsEnabled = !snapshot.IsKillSwitchEngaged && !env.N8nInstalled && env.NodeInstalled;
        StartN8nButton.IsEnabled = !snapshot.IsKillSwitchEngaged && env.N8nInstalled && !env.IsManagedProcessRunning;
        StopN8nButton.IsEnabled = env.IsManagedProcessRunning;
        OpenEditorButton.IsEnabled = env.IsHealthy || env.IsManagedProcessRunning;
    }

    private void BindWorkflows(DelegatedWorkerSettings settings)
    {
        IReadOnlyList<DelegatedWorkflowDefinition> list = settings.Workflows ?? [];
        EmptyWorkflowsText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var items = list.Select(w => new WorkflowRowViewModel(
            Id: w.Id,
            Name: w.Name,
            Description: string.IsNullOrWhiteSpace(w.Description) ? "Nessuna descrizione." : w.Description,
            EngineLabel: w.Engine == DelegatedWorkerEngine.N8nLocal ? "n8n locale" : "Zapier cloud",
            EngineBadgeBg: w.Engine == DelegatedWorkerEngine.N8nLocal ? "#2038BDF8" : "#26F59E0B",
            EngineBadgeFg: w.Engine == DelegatedWorkerEngine.N8nLocal ? "#0284C7" : "#B45309",
            RiskLabel: w.EffectiveRiskLevel == ToolRiskLevel.DestructiveOrAdmin ? "Sensibile · solo PC" : "Standard · conferma",
            RiskBadgeBg: w.EffectiveRiskLevel == ToolRiskLevel.DestructiveOrAdmin ? "#20EF4444" : "#2064748B",
            RiskBadgeFg: w.EffectiveRiskLevel == ToolRiskLevel.DestructiveOrAdmin ? "#DC2626" : "#475569",
            TargetSummary: w.Engine == DelegatedWorkerEngine.N8nLocal
                ? $"Destinazione locale: http://127.0.0.1:{settings.N8nPort}/webhook/{w.N8nWebhookPath}"
                : w.HasZapierWebhookUrl
                    ? "Destinazione cloud: hooks.zapier.com (URL cifrato con DPAPI)"
                    : "URL Catch Hook Zapier mancante — ricrealo inserendo l'URL.",
            CopyJsonVisibility: w.Engine == DelegatedWorkerEngine.N8nLocal ? Visibility.Visible : Visibility.Collapsed
        )).ToList();

        WorkflowsList.ItemsSource = items;
    }

    private void LoadExamples()
    {
        ExamplesList.ItemsSource = DelegatedWorkerGuards.GetGuidedExamples()
            .Select(e => new ExampleRowViewModel(
                e.Id,
                e.Name,
                e.Description,
                $"Esempio in chat: \"{e.SamplePromptIt}\""))
            .ToList();
    }

    private async Task RefreshStatusInternalAsync(bool probeHealth)
    {
        if (_service is null)
        {
            return;
        }

        try
        {
            DelegatedWorkerStatusSnapshot snap = await _service.RefreshStatusAsync(probeHealth).ConfigureAwait(true);
            ApplySnapshot(snap);
        }
        catch (Exception ex)
        {
            FeedbackText.Text = $"Errore verifica stato: {ex.Message}";
        }
    }

    private async void EnabledToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi || _service is null)
        {
            return;
        }

        bool enabled = EnabledToggle.IsChecked == true;
        DelegatedWorkerSettings updated = await _service.SetEnabledAsync(enabled).ConfigureAwait(true);
        ApplySettings(updated);
        FeedbackText.Text = enabled
            ? "Operaio delegato attivato subito."
            : "Operaio delegato disattivato subito.";
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private async void EngineRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi || _service is null)
        {
            return;
        }

        DelegatedWorkerEngine engine = EngineZapierRadio.IsChecked == true
            ? DelegatedWorkerEngine.ZapierCloud
            : DelegatedWorkerEngine.N8nLocal;

        DelegatedWorkerSettings updated = await _service.SetActiveEngineAsync(engine).ConfigureAwait(true);
        ApplySettings(updated);
        FeedbackText.Text = engine == DelegatedWorkerEngine.N8nLocal
            ? "Motore impostato subito su n8n locale (dati in casa)."
            : "Motore impostato subito su Zapier cloud (i dati dei flussi passano su server Zapier).";
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AutoStartN8nToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi || _service is null)
        {
            return;
        }

        bool autoStart = AutoStartN8nToggle.IsChecked == true;
        _service.SetAutoStartN8n(autoStart);
        FeedbackText.Text = autoStart
            ? "Avvio automatico di n8n locale attivato subito."
            : "Avvio automatico di n8n locale disattivato subito.";
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void N8nPortBox_LostFocus(object sender, RoutedEventArgs e) => CommitN8nPort();

    private void N8nPortBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitN8nPort();
            Keyboard.ClearFocus();
        }
    }

    private void CommitN8nPort()
    {
        if (_isSyncingUi || _service is null)
        {
            return;
        }

        if (!int.TryParse(N8nPortBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int port))
        {
            N8nPortBox.Text = _service.Settings.N8nPort.ToString(CultureInfo.InvariantCulture);
            FeedbackText.Text = "Porta non valida: inserisci un numero tra 1024 e 65535.";
            return;
        }

        if (port == _service.Settings.N8nPort)
        {
            return;
        }

        if (_service.TrySetN8nPort(port, out string msg))
        {
            ApplySettings(_service.Settings);
            FeedbackText.Text = msg;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            _ = RefreshStatusInternalAsync(probeHealth: true);
        }
        else
        {
            N8nPortBox.Text = _service.Settings.N8nPort.ToString(CultureInfo.InvariantCulture);
            FeedbackText.Text = msg;
        }
    }

    private async void InstallNode_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        InstallNodeButton.IsEnabled = false;
        FeedbackText.Text = "Installazione guidata di Node.js LTS in corso…";
        try
        {
            N8nInstallResult res = await _service.InstallNodeGuidedAsync().ConfigureAwait(true);
            FeedbackText.Text = res.Message;
        }
        finally
        {
            InstallNodeButton.IsEnabled = true;
        }
    }

    private async void InstallN8n_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        InstallN8nButton.IsEnabled = false;
        FeedbackText.Text = "Download e installazione di n8n ufficiale in corso (può richiedere qualche minuto)…";
        try
        {
            N8nInstallResult res = await _service.InstallN8nAsync().ConfigureAwait(true);
            FeedbackText.Text = res.Message;
        }
        finally
        {
            await RefreshStatusInternalAsync(probeHealth: false).ConfigureAwait(true);
        }
    }

    private async void StartN8n_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        StartN8nButton.IsEnabled = false;
        FeedbackText.Text = "Avvio di n8n locale in corso…";
        N8nProcessResult res = await _service.StartN8nAsync().ConfigureAwait(true);
        FeedbackText.Text = res.Message;
    }

    private async void StopN8n_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        N8nProcessResult res = await _service.StopN8nAsync().ConfigureAwait(true);
        FeedbackText.Text = res.Message;
    }

    private void OpenN8nEditor_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        _service.TryOpenN8nEditor(out string msg);
        FeedbackText.Text = msg;
    }

    private void OpenZapier_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        _service.TryOpenZapier(out string msg);
        FeedbackText.Text = msg;
    }

    private async void RefreshStatus_Click(object sender, RoutedEventArgs e)
    {
        FeedbackText.Text = "Verifica stato in corso…";
        await RefreshStatusInternalAsync(probeHealth: true).ConfigureAwait(true);
        FeedbackText.Text = "Stato aggiornato.";
    }

    private void CopyWebhookSecret_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        string secret = _service.GetOrCreateN8nWebhookSecret();
        Clipboard.SetText(secret);
        FeedbackText.Text = $"Segreto copiato negli appunti. In n8n crea una credenziale Header Auth con nome \"{DelegatedWorkerDefaults.WebhookSecretHeaderName}\" e incollalo.";
    }

    private void RotateWebhookSecret_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        string secret = _service.RotateN8nWebhookSecret();
        Clipboard.SetText(secret);
        FeedbackText.Text = "Nuovo segreto generato e copiato negli appunti. Aggiorna la credenziale Header Auth in n8n.";
    }

    private void AddWorkflow_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;

        DelegatedWorkerEngine engine = _service.Settings.ActiveEngine;
        ToolRiskLevel risk = (NewWorkflowRiskCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "DestructiveOrAdmin"
            ? ToolRiskLevel.DestructiveOrAdmin
            : ToolRiskLevel.ReversibleWrite;

        bool ok = _service.TryAddOrUpdateWorkflow(
            name: NewWorkflowNameBox.Text,
            description: NewWorkflowDescBox.Text,
            engine: engine,
            n8nWebhookPath: engine == DelegatedWorkerEngine.N8nLocal ? NewN8nPathBox.Text : null,
            zapierWebhookUrl: engine == DelegatedWorkerEngine.ZapierCloud ? NewZapierUrlBox.Password : null,
            riskLevel: risk,
            out _,
            out string msg);

        FeedbackText.Text = msg;
        if (ok)
        {
            NewWorkflowNameBox.Clear();
            NewWorkflowDescBox.Clear();
            NewN8nPathBox.Clear();
            NewZapierUrlBox.Clear();
            ApplySettings(_service.Settings);
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async void TestWorkflow_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null || sender is not FrameworkElement { Tag: string id }) return;
        FeedbackText.Text = "Esecuzione di prova in corso (con verifica conferma Grail)…";
        DelegatedWorkflowRunResult res = await _service.RunWorkflowAsync(
            id,
            note: "Test manuale dalle impostazioni Grail",
            alreadyConfirmedStandardByPolicy: false).ConfigureAwait(true);
        FeedbackText.Text = res.Message;
    }

    private void CopyWorkflowJson_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null || sender is not FrameworkElement { Tag: string id }) return;
        DelegatedWorkflowDefinition? wf = _service.GetWorkflows().FirstOrDefault(w => string.Equals(w.Id, id, StringComparison.OrdinalIgnoreCase));
        if (wf is null || string.IsNullOrWhiteSpace(wf.N8nWebhookPath)) return;

        string json = DelegatedWorkerGuards.BuildImportableN8nWorkflowJson(wf.Name, wf.N8nWebhookPath);
        Clipboard.SetText(json);
        FeedbackText.Text = $"JSON n8n copiato negli appunti per \"{wf.Name}\". Apri un nuovo workflow in n8n, premi Ctrl+V, collega la credenziale Header Auth e attivalo.";
    }

    private void RemoveWorkflow_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null || sender is not FrameworkElement { Tag: string id }) return;
        if (_service.RemoveWorkflow(id))
        {
            ApplySettings(_service.Settings);
            FeedbackText.Text = "Flusso rimosso.";
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ImportExample_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null || sender is not FrameworkElement { Tag: string id }) return;
        DelegatedWorkflowExample? ex = DelegatedWorkerGuards.GetGuidedExamples().FirstOrDefault(x => x.Id == id);
        if (ex is null) return;

        DelegatedWorkerEngine engine = _service.Settings.ActiveEngine;
        if (engine == DelegatedWorkerEngine.ZapierCloud)
        {
            NewWorkflowNameBox.Text = ex.Name;
            NewWorkflowDescBox.Text = ex.Description;
            NewWorkflowRiskCombo.SelectedIndex = ex.RiskLevel == ToolRiskLevel.DestructiveOrAdmin ? 1 : 0;
            FeedbackText.Text = $"Esempio \"{ex.Name}\" precompilato. {ex.ZapierStepsIt}";
            return;
        }

        bool ok = _service.TryAddOrUpdateWorkflow(
            name: ex.Name,
            description: ex.Description,
            engine: DelegatedWorkerEngine.N8nLocal,
            n8nWebhookPath: ex.DefaultN8nWebhookPath,
            zapierWebhookUrl: null,
            riskLevel: ex.RiskLevel,
            out _,
            out string msg,
            explicitId: ex.Id,
            isExample: true);

        FeedbackText.Text = ok
            ? $"{msg} Ora premi \"Copia JSON n8n\" e incollalo nell'editor n8n (Ctrl+V)."
            : msg;

        if (ok)
        {
            ApplySettings(_service.Settings);
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void CopyExampleJson_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string id }) return;
        DelegatedWorkflowExample? ex = DelegatedWorkerGuards.GetGuidedExamples().FirstOrDefault(x => x.Id == id);
        if (ex is null) return;

        Clipboard.SetText(DelegatedWorkerGuards.BuildImportableN8nWorkflowJson(ex.Name, ex.DefaultN8nWebhookPath));
        FeedbackText.Text = $"JSON n8n copiato per l'esempio \"{ex.Name}\". Incollalo in n8n con Ctrl+V.";
    }

    private static SolidColorBrush BrushFromHex(string hex) =>
        (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

    private sealed record WorkflowRowViewModel(
        string Id,
        string Name,
        string Description,
        string EngineLabel,
        string EngineBadgeBg,
        string EngineBadgeFg,
        string RiskLabel,
        string RiskBadgeBg,
        string RiskBadgeFg,
        string TargetSummary,
        Visibility CopyJsonVisibility);

    private sealed record ExampleRowViewModel(
        string Id,
        string Name,
        string Description,
        string SamplePromptText);
}
