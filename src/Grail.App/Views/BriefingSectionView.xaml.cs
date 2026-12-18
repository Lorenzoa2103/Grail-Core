using System.Windows;
using System.Windows.Controls;
using Grail.Core.Integrations;
using Grail.Core.Perception;

namespace Grail.App.Views;

public partial class BriefingSectionView : UserControl
{
    private PerceptionService? _perceptionService;
    private EmailCalendarService? _emailCalendarService;
    public event EventHandler? OpenIntegrationsRequested;

    public BriefingSectionView() => InitializeComponent();

    public void Initialize(PerceptionService perceptionService, EmailCalendarService emailCalendarService)
    {
        _perceptionService = perceptionService;
        _emailCalendarService = emailCalendarService;
        RefreshUi();
    }

    public void RefreshUi()
    {
        if (_emailCalendarService is not null)
        {
            EmailCalendarStatus s = _emailCalendarService.GetStatus();
            StatusText.Text = s.EmailMessage + " " + s.CalendarMessage;
        }
        RefreshReminders();
    }

    private void RefreshReminders()
    {
        if (_perceptionService is null) return;
        RemindersListBox.ItemsSource = _perceptionService.GetReminders(includeCompleted: false)
            .OrderBy(r => r.DueUtc)
            .Select(r => new ReminderRow(r.Id, $"{r.DueUtc.ToLocalTime():dd/MM HH:mm} · {r.Title}"))
            .ToArray();
    }

    private async void GenerateBriefing_Click(object sender, RoutedEventArgs e)
    {
        if (_perceptionService is null || _emailCalendarService is null) return;
        GenerateBriefingButton.IsEnabled = false;
        try
        {
            BriefingSnapshot snap = await _perceptionService.GenerateBriefingAsync(sendNotifications: false);
            IReadOnlyList<string> extra = await _emailCalendarService.BuildBriefingSectionsAsync();
            var sections = snap.Sections.Concat(extra).ToArray();
            BriefingOutputBox.Text = snap.Title + Environment.NewLine + Environment.NewLine +
                string.Join(Environment.NewLine, sections.Select(s => "• " + s));
            StatusText.Text = "Briefing generato ora, senza notifiche duplicate.";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Briefing non generato: {ex.Message}";
        }
        finally { GenerateBriefingButton.IsEnabled = true; RefreshUi(); }
    }

    private void AddReminder_Click(object sender, RoutedEventArgs e)
    {
        if (_perceptionService is null) return;
        string title = (NewReminderTitleBox.Text ?? string.Empty).Trim();
        if (title.Length == 0) { StatusText.Text = "Scrivi cosa devo ricordarti."; return; }
        int minutes = int.TryParse(NewReminderMinutesBox.Text, out int parsed)
            ? Math.Clamp(parsed, 1, 10_080) : 30;
        ReminderItem item = _perceptionService.AddReminder(title, DateTimeOffset.UtcNow.AddMinutes(minutes), "briefing-sidebar");
        NewReminderTitleBox.Clear();
        StatusText.Text = $"Promemoria aggiunto per le {item.DueUtc.ToLocalTime():HH:mm}.";
        RefreshReminders();
    }

    private void CompleteReminder_Click(object sender, RoutedEventArgs e)
    {
        if (_perceptionService is not null && sender is FrameworkElement { Tag: string id })
            _perceptionService.CompleteReminder(id);
        RefreshReminders();
    }

    private void DeleteReminder_Click(object sender, RoutedEventArgs e)
    {
        if (_perceptionService is not null && sender is FrameworkElement { Tag: string id })
            _perceptionService.DeleteReminder(id);
        RefreshReminders();
    }

    private void OpenIntegrations_Click(object sender, RoutedEventArgs e) =>
        OpenIntegrationsRequested?.Invoke(this, EventArgs.Empty);

    private sealed record ReminderRow(string Id, string DisplayLabel);
}
