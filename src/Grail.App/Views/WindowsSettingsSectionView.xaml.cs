using System.Windows;
using System.Windows.Controls;
using Grail.Core.Elevated;
using Grail.Core.OsCopilot;
using Grail.Core.Policy;
using Grail.Core.Settings;
using Grail.Core.UiAutomation;
using Grail.Tools.Maintenance;
using Grail.Tools.System;

namespace Grail.App.Views;

public partial class WindowsSettingsSectionView : UserControl
{
    private ReversibleSettingsService? _settingsService;
    private ElevatedHelperClientService? _elevatedHelperService;
    private UiAutomationService? _uiAutomationService;
    private WindowsStartupManager? _startupManager;
    private KillSwitch? _killSwitch;
    private OsCopilotService? _osCopilotService;
    private readonly UserMaintenanceServiceStore _userMaintenanceStore = new();

    public WindowsSettingsSectionView()
    {
        InitializeComponent();
    }

    public void Initialize(
        ReversibleSettingsService settingsService,
        ElevatedHelperClientService elevatedHelperService,
        UiAutomationService uiAutomationService,
        WindowsStartupManager startupManager,
        KillSwitch killSwitch,
        OsCopilotService? osCopilotService = null)
    {
        _settingsService = settingsService;
        _elevatedHelperService = elevatedHelperService;
        _uiAutomationService = uiAutomationService;
        _startupManager = startupManager;
        _killSwitch = killSwitch;
        _osCopilotService = osCopilotService;

        StartupCheckBox.IsChecked = _startupManager.IsEnabled();
        StartupStatusText.Text = StartupCheckBox.IsChecked == true
            ? "Avvio automatico in background attivo per il tuo account Windows."
            : "Avvio automatico disattivato.";

        SettingsComboBox.ItemsSource = ReversibleSettingsCatalog.All;
        SettingsComboBox.SelectedIndex = 0;

        ReloadMaintenanceServices(selectId: null);
    }

    public void SetActionsEnabled(bool enabled)
    {
        bool allow = enabled && (_killSwitch is null || !_killSwitch.IsEngaged);
        ApplySettingButton.IsEnabled = allow;
        UndoSettingButton.IsEnabled = allow;
        ElevatedStatusButton.IsEnabled = allow;
        ElevatedRestartButton.IsEnabled = allow;
        ElevatedFlushDnsButton.IsEnabled = allow;
        AddCustomServiceButton.IsEnabled = allow;
    }

    public void SetHotkeysInfo(string text)
    {
        HotkeysInfoText.Text = text;
    }

    private void ReloadMaintenanceServices(string? selectId)
    {
        IReadOnlyList<ElevatedServiceDefinition> all = ElevatedHelperCatalog.GetAllServices(_userMaintenanceStore);
        ElevatedServiceComboBox.ItemsSource = all;

        int index = 0;
        if (!string.IsNullOrWhiteSpace(selectId))
        {
            for (int i = 0; i < all.Count; i++)
            {
                if (string.Equals(all[i].Id, selectId, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }
        }

        if (all.Count > 0)
        {
            ElevatedServiceComboBox.SelectedIndex = index;
        }
    }

    private void ElevatedServiceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RemoveCustomServiceButton.IsEnabled =
            ElevatedServiceComboBox.SelectedItem is ElevatedServiceDefinition def &&
            def.Id.StartsWith(UserMaintenanceServiceStore.CustomPrefix, StringComparison.OrdinalIgnoreCase);
    }

    private async void ScanPcServices_Click(object sender, RoutedEventArgs e)
    {
        ScanPcServicesButton.IsEnabled = false;
        ElevatedStatusText.Text = "Ricerca servizi installati sul PC in corso...";
        try
        {
            IReadOnlyList<DiscoveredServiceCandidate> candidates = await Task.Run(
                () => WindowsServiceDiscovery.ListAvailableMaintenanceCandidates(_userMaintenanceStore));
            AvailableServicesComboBox.ItemsSource = candidates;
            if (candidates.Count > 0)
            {
                AvailableServicesComboBox.SelectedIndex = 0;
                ElevatedStatusText.Text = $"Trovati {candidates.Count} servizi aggiungibili. Scegline uno e premi 'Aggiungi servizio'.";
            }
            else
            {
                ElevatedStatusText.Text = "Nessun nuovo servizio aggiuntivo rilevato.";
            }
        }
        finally
        {
            ScanPcServicesButton.IsEnabled = true;
        }
    }

    private void AvailableServicesComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AvailableServicesComboBox.SelectedItem is DiscoveredServiceCandidate cand)
        {
            CustomServiceNameBox.Text = cand.ServiceName;
            CustomServiceLabelBox.Text = cand.DisplayName;
        }
    }

    private void AddCustomService_Click(object sender, RoutedEventArgs e)
    {
        (bool ok, ElevatedServiceDefinition? created, string msg) = _userMaintenanceStore.AddService(
            CustomServiceNameBox.Text,
            CustomServiceLabelBox.Text);
        ElevatedStatusText.Text = msg;
        if (!ok || created is null)
        {
            return;
        }

        CustomServiceNameBox.Clear();
        CustomServiceLabelBox.Clear();
        ReloadMaintenanceServices(created.Id);
    }

    private void RemoveCustomService_Click(object sender, RoutedEventArgs e)
    {
        if (ElevatedServiceComboBox.SelectedItem is not ElevatedServiceDefinition def ||
            !def.Id.StartsWith(UserMaintenanceServiceStore.CustomPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (_userMaintenanceStore.RemoveService(def.Id))
        {
            ElevatedStatusText.Text = $"Servizio '{def.DisplayName}' rimosso dall'elenco personale.";
            ReloadMaintenanceServices(selectId: null);
        }
    }

    private void StartupCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_startupManager is null)
        {
            return;
        }

        bool requested = StartupCheckBox.IsChecked == true;
        try
        {
            bool changed = _startupManager.SetEnabled(requested, startMinimized: true);
            if (changed)
            {
                StartupStatusText.Text = requested
                    ? "Avvio automatico con Windows attivato (Grail si avvia in background accanto all'orologio)."
                    : "Avvio automatico con Windows disattivato.";
            }
        }
        catch (Exception ex)
        {
            StartupCheckBox.IsChecked = _startupManager.IsEnabled();
            StartupStatusText.Text = $"Impossibile aggiornare l'avvio automatico: {ex.Message}";
        }
    }

    private void SettingsComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settingsService is null || SettingsComboBox.SelectedItem is not ReversibleSettingDefinition def)
        {
            return;
        }

        SettingValueComboBox.ItemsSource = def.Options.Select(o => o.Label).ToList();
        SettingValueComboBox.SelectedIndex = 0;
        SettingCurrentState? state = _settingsService.GetCurrentStates().FirstOrDefault(s => s.Definition.Id == def.Id);
        SettingsStatusText.Text = $"{def.DisplayName}: valore attuale '{state?.EffectiveLabel ?? "?"}'.";
    }

    private async void ApplySetting_Click(object sender, RoutedEventArgs e)
    {
        if (_settingsService is null ||
            SettingsComboBox.SelectedItem is not ReversibleSettingDefinition def ||
            SettingValueComboBox.SelectedItem is not string label)
        {
            return;
        }

        ApplySettingButton.IsEnabled = false;
        try
        {
            SettingsOperationResult result = await _settingsService.ApplyAsync(def.Id, label, "ui");
            SettingsStatusText.Text = result.Message;
        }
        finally
        {
            ApplySettingButton.IsEnabled = _killSwitch is null || !_killSwitch.IsEngaged;
        }
    }

    private async void UndoSetting_Click(object sender, RoutedEventArgs e)
    {
        if (_settingsService is null)
        {
            return;
        }

        UndoSettingButton.IsEnabled = false;
        try
        {
            SettingsOperationResult result = await _settingsService.UndoAsync(changeId: null, "ui");
            SettingsStatusText.Text = result.Message;
        }
        finally
        {
            UndoSettingButton.IsEnabled = _killSwitch is null || !_killSwitch.IsEngaged;
        }
    }

    private async void ElevatedStatus_Click(object sender, RoutedEventArgs e) =>
        await RunElevatedUiAsync(ElevatedOperation.GetServiceStatus).ConfigureAwait(true);

    private async void ElevatedRestart_Click(object sender, RoutedEventArgs e) =>
        await RunElevatedUiAsync(ElevatedOperation.RestartService).ConfigureAwait(true);

    private async void ElevatedFlushDns_Click(object sender, RoutedEventArgs e) =>
        await RunElevatedUiAsync(ElevatedOperation.FlushDnsCache).ConfigureAwait(true);

    private async Task RunElevatedUiAsync(ElevatedOperation operation)
    {
        if (_elevatedHelperService is null)
        {
            return;
        }

        string? serviceId = ElevatedServiceComboBox.SelectedItem is ElevatedServiceDefinition def ? def.Id : null;
        ElevatedStatusButton.IsEnabled = false;
        ElevatedRestartButton.IsEnabled = false;
        ElevatedFlushDnsButton.IsEnabled = false;
        try
        {
            ElevatedOperationResult result = await _elevatedHelperService
                .ExecuteAsync(operation.ToString(), serviceId, "ui")
                .ConfigureAwait(true);
            ElevatedStatusText.Text = result.Message;
        }
        finally
        {
            bool enabled = _killSwitch is null || !_killSwitch.IsEngaged;
            ElevatedStatusButton.IsEnabled = enabled;
            ElevatedRestartButton.IsEnabled = enabled;
            ElevatedFlushDnsButton.IsEnabled = enabled;
        }
    }

    private async void UiRefreshWindows_Click(object sender, RoutedEventArgs e) =>
        await RefreshOpenWindowsAsync().ConfigureAwait(true);

    private async Task RefreshOpenWindowsAsync()
    {
        UiRefreshWindowsButton.IsEnabled = false;
        UiAutomationStatusText.Text = "Lettura finestre e risorse in corso...";
        try
        {
            if (_osCopilotService is not null)
            {
                OsWindowListResult first = await Task.Run(() =>
                    _osCopilotService.ListWindows(maxWindows: 40, triggerSource: "ui")).ConfigureAwait(true);
                if (!first.IsSuccess)
                {
                    UiAutomationStatusText.Text = first.Message;
                    return;
                }

                OsWindowListResult finalRes = first;
                if (first.Windows.Count > 0 && first.Windows.All(w => w.CpuPercent is null))
                {
                    // Brief non-blocking sample gap so CPU% delta is populated on the very first click.
                    await Task.Delay(180).ConfigureAwait(true);
                    OsWindowListResult second = await Task.Run(() =>
                        _osCopilotService.ListWindows(maxWindows: 40, triggerSource: "ui")).ConfigureAwait(true);
                    if (second.IsSuccess)
                    {
                        finalRes = second;
                    }
                }

                List<OpenWindowRowItem> rows = finalRes.Windows
                    .Select(w => new OpenWindowRowItem(
                        w.WindowHandle,
                        $"[{w.ProcessName}] {w.Title}",
                        BuildResourceSummary(w)))
                    .ToList();

                OpenWindowsListBox.ItemsSource = rows;
                UiWindowsComboBox.ItemsSource = rows;
                if (rows.Count > 0)
                {
                    UiWindowsComboBox.SelectedIndex = 0;
                }

                UiAutomationStatusText.Text = $"{finalRes.Message}{(finalRes.WasTruncated ? " (elenco abbreviato)" : string.Empty)}";
                return;
            }

            if (_uiAutomationService is null)
            {
                return;
            }

            UiListWindowsResult fallback = _uiAutomationService.ListWindows(maxWindows: 30, triggerSource: "ui");
            if (!fallback.IsSuccess)
            {
                UiAutomationStatusText.Text = fallback.Message;
                return;
            }

            List<OpenWindowRowItem> fallbackRows = fallback.Windows
                .Select(w => new OpenWindowRowItem(
                    w.WindowHandle,
                    $"[{w.ProcessName}] {w.Title}",
                    $"PID: {w.ProcessId}"))
                .ToList();
            OpenWindowsListBox.ItemsSource = fallbackRows;
            UiWindowsComboBox.ItemsSource = fallbackRows;
            if (fallbackRows.Count > 0)
            {
                UiWindowsComboBox.SelectedIndex = 0;
            }

            UiAutomationStatusText.Text = $"{fallback.Message}{(fallback.WasTruncated ? " (elenco abbreviato)" : string.Empty)}";
        }
        finally
        {
            UiRefreshWindowsButton.IsEnabled = true;
        }
    }

    private void OpenWindowsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OpenWindowsListBox.SelectedItem is OpenWindowRowItem row)
        {
            UiWindowsComboBox.SelectedItem = row;
        }
    }

    private async void FocusWindowRow_Click(object sender, RoutedEventArgs e)
    {
        if (_osCopilotService is null || sender is not FrameworkElement { Tag: long hwnd })
        {
            return;
        }

        OsWindowActionResult res = await _osCopilotService.PerformWindowActionAsync(
            OsWindowAction.Focus,
            windowHandle: hwnd,
            triggerSource: "ui").ConfigureAwait(true);
        UiAutomationStatusText.Text = res.Message;
    }

    private void InspectWindowRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: long hwnd })
        {
            InspectWindowByHandle(hwnd);
        }
    }

    private async void CloseWindowRow_Click(object sender, RoutedEventArgs e)
    {
        if (_osCopilotService is null || sender is not FrameworkElement { Tag: long hwnd })
        {
            return;
        }

        OsWindowActionResult res = await _osCopilotService.PerformWindowActionAsync(
            OsWindowAction.Close,
            windowHandle: hwnd,
            triggerSource: "ui").ConfigureAwait(true);
        UiAutomationStatusText.Text = res.Message;
        if (res.IsSuccess)
        {
            await Task.Delay(200).ConfigureAwait(true);
            await RefreshOpenWindowsAsync().ConfigureAwait(true);
        }
    }

    private void UiInspectControls_Click(object sender, RoutedEventArgs e)
    {
        if (UiWindowsComboBox.SelectedItem is not OpenWindowRowItem selected)
        {
            UiAutomationStatusText.Text = "Premi prima 'Aggiorna finestre' e scegli una finestra dall'elenco.";
            return;
        }

        InspectWindowByHandle(selected.WindowHandle);
    }

    private void InspectWindowByHandle(long windowHandle)
    {
        if (_uiAutomationService is null)
        {
            return;
        }

        UiControlTreeResult result = _uiAutomationService.GetWindowControls(windowHandle, maxDepth: 3, maxNodes: 40, triggerSource: "ui");
        if (!result.IsSuccess)
        {
            UiAutomationStatusText.Text = result.Message;
            UiControlsOutputBox.Visibility = Visibility.Collapsed;
            return;
        }

        IEnumerable<string> lines = result.Controls.Take(20).Select(c =>
            string.IsNullOrEmpty(c.AutomationId)
                ? $"• {c.ControlType}: {c.Name}"
                : $"• {c.ControlType} ({c.AutomationId}): {c.Name}");
        UiAutomationStatusText.Text = $"{result.Message}{(result.WasTruncated ? " (elenco abbreviato)" : string.Empty)}";
        UiControlsOutputBox.Text = string.Join(Environment.NewLine, lines);
        UiControlsOutputBox.Visibility = result.Controls.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string BuildResourceSummary(OsWindowSnapshot w)
    {
        string ram = w.MemoryMb.HasValue ? $"{w.MemoryMb.Value:0.0} MB RAM" : "RAM n/d";
        string cpu = w.CpuPercent.HasValue ? $"{w.CpuPercent.Value:0.0}% CPU" : "CPU n/d";
        string state = w.IsForeground
            ? "In primo piano"
            : w.State switch
            {
                OsWindowState.Minimized => "Ridotta a icona",
                OsWindowState.Maximized => "Massimizzata",
                _ => "Aperta"
            };
        string unsaved = w.HasUnsavedChanges ? " • * Dati non salvati" : string.Empty;
        return $"{ram} • {cpu} • PID {w.ProcessId} • {state}{unsaved}";
    }

    private sealed record OpenWindowRowItem(long WindowHandle, string DisplayLabel, string ResourceSummary);
}
