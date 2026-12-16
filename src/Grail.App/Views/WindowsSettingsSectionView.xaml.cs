using System.Windows;
using System.Windows.Controls;
using Grail.Core.Background;
using Grail.Core.Elevated;
using Grail.Core.Policy;
using Grail.Core.Settings;
using Grail.Core.UiAutomation;
using Grail.Tools.System;

namespace Grail.App.Views;

public partial class WindowsSettingsSectionView : UserControl
{
    private ReversibleSettingsService? _settingsService;
    private ElevatedHelperClientService? _elevatedHelperService;
    private UiAutomationService? _uiAutomationService;
    private WindowsStartupManager? _startupManager;
    private BackgroundServicesSupervisor? _backgroundSupervisor;
    private KillSwitch? _killSwitch;

    public WindowsSettingsSectionView()
    {
        InitializeComponent();
    }

    public void Initialize(
        ReversibleSettingsService settingsService,
        ElevatedHelperClientService elevatedHelperService,
        UiAutomationService uiAutomationService,
        WindowsStartupManager startupManager,
        BackgroundServicesSupervisor backgroundSupervisor,
        KillSwitch killSwitch)
    {
        _settingsService = settingsService;
        _elevatedHelperService = elevatedHelperService;
        _uiAutomationService = uiAutomationService;
        _startupManager = startupManager;
        _backgroundSupervisor = backgroundSupervisor;
        _killSwitch = killSwitch;

        StartupCheckBox.IsChecked = _startupManager.IsEnabled();
        StartupStatusText.Text = StartupCheckBox.IsChecked == true
            ? "Avvio automatico attivo per il tuo account Windows."
            : "Avvio automatico disattivato.";

        SettingsComboBox.ItemsSource = ReversibleSettingsCatalog.All;
        SettingsComboBox.SelectedIndex = 0;

        ElevatedServiceComboBox.ItemsSource = ElevatedHelperCatalog.Services;
        ElevatedServiceComboBox.SelectedIndex = 0;
    }

    public void SetActionsEnabled(bool enabled)
    {
        bool allow = enabled && (_killSwitch is null || !_killSwitch.IsEngaged);
        ApplySettingButton.IsEnabled = allow;
        UndoSettingButton.IsEnabled = allow;
        ElevatedStatusButton.IsEnabled = allow;
        ElevatedRestartButton.IsEnabled = allow;
        ElevatedFlushDnsButton.IsEnabled = allow;
    }

    public void SetHotkeysInfo(string text)
    {
        HotkeysInfoText.Text = text;
    }

    private void StartupCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_startupManager is null || _backgroundSupervisor is null)
        {
            return;
        }

        bool requested = StartupCheckBox.IsChecked == true;
        try
        {
            bool startMinimized = _backgroundSupervisor.CurrentSettings.StartAppMinimized;
            bool changed = _startupManager.SetEnabled(requested, startMinimized: startMinimized);
            if (changed)
            {
                StartupStatusText.Text = requested
                    ? $"Avvio automatico con Windows attivato{(startMinimized ? " (ridotto accanto all'orologio)" : string.Empty)}."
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

    private void UiRefreshWindows_Click(object sender, RoutedEventArgs e)
    {
        if (_uiAutomationService is null)
        {
            return;
        }

        UiListWindowsResult result = _uiAutomationService.ListWindows(maxWindows: 30, triggerSource: "ui");
        if (!result.IsSuccess)
        {
            UiAutomationStatusText.Text = result.Message;
            return;
        }

        List<UiWindowComboItem> items = result.Windows
            .Select(w => new UiWindowComboItem(w.WindowHandle, $"[{w.ProcessName}] {w.Title}"))
            .ToList();
        UiWindowsComboBox.ItemsSource = items;
        if (items.Count > 0)
        {
            UiWindowsComboBox.SelectedIndex = 0;
        }

        UiAutomationStatusText.Text = $"{result.Message}{(result.WasTruncated ? " (elenco abbreviato)" : string.Empty)}";
    }

    private void UiInspectControls_Click(object sender, RoutedEventArgs e)
    {
        if (_uiAutomationService is null)
        {
            return;
        }

        if (UiWindowsComboBox.SelectedItem is not UiWindowComboItem selected)
        {
            UiAutomationStatusText.Text = "Premi prima 'Aggiorna finestre' e scegli una finestra dall'elenco.";
            return;
        }

        UiControlTreeResult result = _uiAutomationService.GetWindowControls(selected.WindowHandle, maxDepth: 3, maxNodes: 40, triggerSource: "ui");
        if (!result.IsSuccess)
        {
            UiAutomationStatusText.Text = result.Message;
            return;
        }

        string sample = string.Join(", ", result.Controls.Take(6).Select(c =>
            string.IsNullOrEmpty(c.AutomationId)
                ? $"{c.ControlType}: {c.Name}"
                : $"{c.ControlType} ({c.AutomationId})"));
        UiAutomationStatusText.Text = $"{result.Message}{(result.WasTruncated ? " (elenco abbreviato)" : string.Empty)} — {sample}";
    }

    private sealed record UiWindowComboItem(long WindowHandle, string DisplayLabel);
}

