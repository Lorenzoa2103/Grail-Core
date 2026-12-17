using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Grail.Core.Perception;
using Microsoft.Win32;

namespace Grail.App.Views;

public partial class PerceptionControl : UserControl
{
    private PerceptionService? _service;
    private bool _isLoading;

    public PerceptionControl()
    {
        InitializeComponent();
    }

    public void Initialize(PerceptionService? service)
    {
        _service = service;
        RefreshUi();
    }

    public void RefreshUi()
    {
        if (_service is null)
        {
            StatusText.Text = "Servizio percezione non disponibile.";
            return;
        }

        _isLoading = true;
        try
        {
            PerceptionSettings s = _service.GetSettings();
            MasterEnabledToggle.IsChecked = s.Enabled;
            ActiveWindowToggle.IsChecked = s.ActiveWindowEnabled;
            GitReposToggle.IsChecked = s.GitReposEnabled;
            SystemResourcesToggle.IsChecked = s.SystemResourcesEnabled;
            CalendarToggle.IsChecked = s.CalendarEnabled;
            GrowingFoldersToggle.IsChecked = s.GrowingFoldersEnabled;
            BatteryPowerToggle.IsChecked = s.BatteryPowerEnabled;
            PollIntervalBox.Text = s.PollIntervalMinutes.ToString(CultureInfo.InvariantCulture);

            DailyBudgetBox.Text = s.DailyBudget.ToString(CultureInfo.InvariantCulture);
            GroupingMinutesBox.Text = s.GroupingWindowMinutes.ToString(CultureInfo.InvariantCulture);
            QuietHoursToggle.IsChecked = s.QuietHoursEnabled;
            QuietStartBox.Text = $"{s.QuietStartHour:00}:{s.QuietStartMinute:00}";
            QuietEndBox.Text = $"{s.QuietEndHour:00}:{s.QuietEndMinute:00}";
            AllowCriticalQuietToggle.IsChecked = s.AllowCriticalInQuietHours;
            NotifyWindowsToggle.IsChecked = s.NotifyWindows;
            NotifyAgentLinkToggle.IsChecked = s.NotifyAgentLink;

            BriefingEnabledToggle.IsChecked = s.BriefingEnabled;
            BriefingTimeBox.Text = $"{s.BriefingHour:00}:{s.BriefingMinute:00}";
            SendBriefingAgentLinkToggle.IsChecked = s.SendBriefingToAgentLink;

            NotificationBudgetState state = _service.GetBudgetState();
            string today = NotificationBudgetEngine.GetLocalDateKey(DateTimeOffset.UtcNow, TimeZoneInfo.Local);
            int sentToday = string.Equals(state.LocalDate, today, StringComparison.Ordinal) ? state.SentTodayCount : 0;
            bool quietNow = NotificationBudgetEngine.IsQuietHours(DateTimeOffset.UtcNow, TimeZoneInfo.Local, s);
            int queued = state.PendingGrouped?.Count ?? 0;
            BudgetStatusText.Text = $"Oggi inviati: {sentToday}/{s.DailyBudget} · In coda raggruppamento: {queued} · Ore silenziose adesso: {(quietNow ? "Sì" : "No")}.";

            RefreshReminders();
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void RefreshReminders()
    {
        if (_service is null) return;
        var rows = _service.GetReminders(includeCompleted: false)
            .Select(r => new ReminderRow(
                r.Id,
                $"{r.DueUtc.ToLocalTime():dd/MM HH:mm} — {r.Title}"))
            .ToList();
        RemindersListBox.ItemsSource = rows;
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null || _isLoading) return;

        PerceptionSettings current = _service.GetSettings();
        int poll = ParseIntOrDefault(PollIntervalBox.Text, current.PollIntervalMinutes);
        int budget = ParseIntOrDefault(DailyBudgetBox.Text, current.DailyBudget);
        int grouping = ParseIntOrDefault(GroupingMinutesBox.Text, current.GroupingWindowMinutes);
        (int qsH, int qsM) = ParseHourMinuteOrDefault(QuietStartBox.Text, current.QuietStartHour, current.QuietStartMinute);
        (int qeH, int qeM) = ParseHourMinuteOrDefault(QuietEndBox.Text, current.QuietEndHour, current.QuietEndMinute);
        (int bH, int bM) = ParseHourMinuteOrDefault(BriefingTimeBox.Text, current.BriefingHour, current.BriefingMinute);

        PerceptionSettings updated = current with
        {
            Enabled = MasterEnabledToggle.IsChecked == true,
            PollIntervalMinutes = poll,
            ActiveWindowEnabled = ActiveWindowToggle.IsChecked == true,
            GitReposEnabled = GitReposToggle.IsChecked == true,
            SystemResourcesEnabled = SystemResourcesToggle.IsChecked == true,
            CalendarEnabled = CalendarToggle.IsChecked == true,
            GrowingFoldersEnabled = GrowingFoldersToggle.IsChecked == true,
            BatteryPowerEnabled = BatteryPowerToggle.IsChecked == true,
            DailyBudget = budget,
            GroupingWindowMinutes = grouping,
            QuietHoursEnabled = QuietHoursToggle.IsChecked == true,
            QuietStartHour = qsH,
            QuietStartMinute = qsM,
            QuietEndHour = qeH,
            QuietEndMinute = qeM,
            AllowCriticalInQuietHours = AllowCriticalQuietToggle.IsChecked == true,
            NotifyWindows = NotifyWindowsToggle.IsChecked == true,
            NotifyAgentLink = NotifyAgentLinkToggle.IsChecked == true,
            BriefingEnabled = BriefingEnabledToggle.IsChecked == true,
            BriefingHour = bH,
            BriefingMinute = bM,
            SendBriefingToAgentLink = SendBriefingAgentLinkToggle.IsChecked == true
        };

        PerceptionSettings saved = _service.UpdateSettings(updated, "ui");
        RefreshUi();
        StatusText.Text = $"Impostazioni salvate. Percezione: {(saved.Enabled ? "attiva" : "spenta")} ({saved.EnabledSensorCount}/6 sorgenti attive).";
    }

    private async void RefreshPreview_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        RefreshPreviewButton.IsEnabled = false;
        PreviewOutputBox.Text = "Lettura di prova in corso…";
        try
        {
            PerceptionPreviewSnapshot snap = await _service.GetPreviewAsync();
            var sb = new StringBuilder();
            sb.AppendLine($"Aggiornato alle {snap.CapturedUtc.ToLocalTime():HH:mm:ss} · Avvisi oggi {snap.SentTodayCount}/{snap.DailyBudget} · Promemoria attivi {snap.PendingRemindersCount} · Ore silenziose: {(snap.IsQuietHoursNow ? "Sì" : "No")}");
            sb.AppendLine();
            foreach (PerceptionPreviewItem item in snap.Items)
            {
                string stateLabel = item.IsEnabled ? "[ATTIVA]" : "[spenta]";
                sb.AppendLine($"{stateLabel} {item.DisplayName}: {item.PreviewText}");
            }

            PreviewOutputBox.Text = sb.ToString().TrimEnd();
        }
        catch (Exception ex)
        {
            PreviewOutputBox.Text = $"Errore durante l'anteprima: {ex.Message}";
        }
        finally
        {
            RefreshPreviewButton.IsEnabled = true;
        }
    }

    private async void GenerateBriefing_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        GenerateBriefingButton.IsEnabled = false;
        try
        {
            BriefingSnapshot snap = await _service.GenerateBriefingAsync(sendNotifications: true);
            BriefingOutputBox.Text = $"{snap.Title}\n\n" + string.Join("\n• ", snap.Sections.Prepend(string.Empty)).Trim();
            BriefingOutputBox.Visibility = Visibility.Visible;
            StatusText.Text = $"Briefing generato. Notifica Windows: {(snap.WindowsNotified ? "inviata" : "no")} · Adolf/AgentLink: {(snap.AgentLinkNotified ? "inviato" : "no")}.";
            RefreshUi();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Errore generazione briefing: {ex.Message}";
        }
        finally
        {
            GenerateBriefingButton.IsEnabled = true;
        }
    }

    private void AddReminder_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        string title = (NewReminderTitleBox.Text ?? string.Empty).Trim();
        int minutes = Math.Clamp(ParseIntOrDefault(NewReminderMinutesBox.Text, 30), 1, 10_080);
        if (string.IsNullOrWhiteSpace(title))
        {
            StatusText.Text = "Scrivi il testo del promemoria prima di aggiungerlo.";
            return;
        }

        try
        {
            ReminderItem item = _service.AddReminder(title, DateTimeOffset.UtcNow.AddMinutes(minutes), "ui");
            NewReminderTitleBox.Text = string.Empty;
            RefreshReminders();
            StatusText.Text = $"Promemoria aggiunto per le {item.DueUtc.ToLocalTime():HH:mm}.";
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void CompleteReminder_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null || sender is not FrameworkElement { Tag: string id }) return;
        if (_service.CompleteReminder(id))
        {
            RefreshReminders();
            StatusText.Text = "Promemoria segnato come completato.";
        }
    }

    private void DeleteReminder_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null || sender is not FrameworkElement { Tag: string id }) return;
        if (_service.DeleteReminder(id))
        {
            RefreshReminders();
            StatusText.Text = "Promemoria eliminato.";
        }
    }

    private void ExportData_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        var dlg = new SaveFileDialog
        {
            Title = "Esporta metadati percezione Grail",
            Filter = "File JSON (*.json)|*.json",
            FileName = $"grail-perception-metadata-{DateTime.Now:yyyyMMdd-HHmm}.json"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            string json = _service.ExportDataJson();
            File.WriteAllText(dlg.FileName, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            StatusText.Text = "Metadati di percezione esportati con successo (nessun contenuto file o segreto incluso).";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Errore durante l'esportazione: {ex.Message}";
        }
    }

    private void ClearData_Confirmed(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        int removed = _service.ClearData(includeReminders: false);
        RefreshUi();
        StatusText.Text = removed > 0
            ? "Dati di percezione cancellati (eventi, contatori e baseline cartelle). I promemoria e le impostazioni restano."
            : "Nessun dato di percezione da cancellare.";
    }

    private static int ParseIntOrDefault(string? text, int fallback) =>
        int.TryParse((text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;

    private static (int Hour, int Minute) ParseHourMinuteOrDefault(string? text, int fallbackH, int fallbackM)
    {
        string raw = (text ?? string.Empty).Trim();
        string[] parts = raw.Split(':');
        if (parts.Length == 2 &&
            int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h) &&
            int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int m) &&
            h is >= 0 and <= 23 && m is >= 0 and <= 59)
        {
            return (h, m);
        }

        return (fallbackH, fallbackM);
    }

    private sealed record ReminderRow(string Id, string DisplayLabel);
}

