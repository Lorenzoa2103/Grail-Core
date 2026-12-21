using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Grail.Core.Agent;
using Grail.Core.Chat;
using Grail.Core.Presence;
using Grail.Core.Storage;
using Grail.Core.Voice;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace Grail.App.Views;

/// <summary>
/// Transparent floating JARVIS orb that expands into a compact Grail Chat panel.
/// Shares the exact same <see cref="ChatService"/>, active conversation, AI cascade, policy and kill switch.
/// Uses zero idle animations to keep CPU usage at zero when resting.
/// </summary>
public partial class FloatingWidgetWindow : Window
{
    private const double OrbShadowPadding = 14;
    private const double PanelWidth = 368;
    private const double PanelHeight = 468;
    private const double PanelShadowPadding = 14;
    private const int MaxDisplayedMessages = 40;
    private const double DragThresholdDip = 5.0;

    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const uint MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;

    private readonly ChatService _chatService;
    private readonly Func<string> _getActiveConversationId;
    private readonly ObservableCollection<ChatSectionView.ChatMessageViewItem> _messages = [];
    private readonly ObservableCollection<ChatConversation> _sessions = [];
    private readonly ObservableCollection<SlashCommandItem> _slashSuggestions = [];
    private bool _suppressSessionSelection;

    private PresenceSettings _settings = PresenceSettings.Default;
    private double _orbLeft;
    private double _orbTop;
    private bool _isExpanded;
    private bool _isBusy;
    private bool _isKillSwitchEngaged;
    private bool _allowClose;

    private readonly DispatcherTimer _eyesBadgeHideTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private bool _isPointerDown;
    private bool _isDragging;
    private Drawing.Point _dragStartScreenPx;
    private double _dragStartOrbLeft;
    private double _dragStartOrbTop;

    public event EventHandler<WidgetPosition>? PositionChanged;
    public event EventHandler? OpenFullWindowRequested;
    public event EventHandler? HideWidgetRequested;
    public event EventHandler<ChatTurnResult>? TurnCompleted;
    public event EventHandler? VoiceToggleRequested;
    public event EventHandler<string>? ConversationSelected;
    public event EventHandler? NewConversationRequested;
    public event EventHandler<string>? OpenSectionRequested;
    public event EventHandler? CaptureReportRequested;

    public bool IsExpanded => _isExpanded;

    public FloatingWidgetWindow(ChatService chatService, Func<string> getActiveConversationId)
    {
        InitializeComponent();
        _chatService = chatService;
        _getActiveConversationId = getActiveConversationId;
        MiniMessagesList.ItemsSource = _messages;
        MiniSessionComboBox.ItemsSource = _sessions;
        MiniSlashCommandList.ItemsSource = _slashSuggestions;
        _chatService.AgentProgressChanged += ChatService_AgentProgressChanged;
        _eyesBadgeHideTimer.Tick += (_, _) =>
        {
            _eyesBadgeHideTimer.Stop();
            OrbEyesBadge.Visibility = Visibility.Collapsed;
            MiniEyesBadge.Visibility = Visibility.Collapsed;
        };
    }

    private void ChatService_AgentProgressChanged(object? sender, AgentRunSnapshot snapshot) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (_isExpanded &&
                string.Equals(snapshot.ConversationId, _getActiveConversationId(), StringComparison.Ordinal) &&
                !(_chatService.IsAgentRunDismissed(snapshot.RunId) &&
                  snapshot.Status is not AgentRunStatus.Running and not AgentRunStatus.AwaitingPlanApproval))
            {
                MiniAgentTimeline.UpdateSnapshot(snapshot);
            }
        });

    private void MiniAgentTimeline_RunDismissed(object? sender, string runId) =>
        _chatService.DismissAgentRun(runId);

    private void MiniAgentTimeline_CancelSubagentRequested(object? sender, string subagentId) =>
        _chatService?.CancelSubagent(subagentId);

    private void MiniAgentTimeline_CancelRunRequested(object? sender, EventArgs e)
    {
        if (_chatService.CancelActiveRun())
        {
            MiniChatStatusText.Text = "Annullamento...";
        }
    }

    private async void MiniAgentTimeline_ApprovePlanRequested(object? sender, string planId)
    {
        string convId = _getActiveConversationId();
        if (_isBusy || string.IsNullOrWhiteSpace(convId)) return;
        await RunMiniTurnAsync(() => _chatService.ApprovePendingPlanAsync(convId, planId), "Esecuzione piano...");
    }

    private async void MiniAgentTimeline_ModifyPlanRequested(object? sender, (string PlanId, string Feedback) args)
    {
        string convId = _getActiveConversationId();
        if (_isBusy || string.IsNullOrWhiteSpace(convId)) return;
        await RunMiniTurnAsync(() => _chatService.ModifyPendingPlanAsync(convId, args.Feedback, args.PlanId), "Aggiornamento piano...");
    }

    private void MiniAgentTimeline_CancelPlanRequested(object? sender, string planId)
    {
        string convId = _getActiveConversationId();
        if (!string.IsNullOrWhiteSpace(convId) && _chatService.CancelPendingPlan(convId, planId))
        {
            MiniChatStatusText.Text = "Piano annullato";
        }
    }

    private async void MiniAgentTimeline_UndoLastRequested(object? sender, string? runId)
    {
        if (_isBusy) return;
        _isBusy = true;
        UpdateInputEnabled();
        MiniChatStatusText.Text = "Ripristino...";
        try
        {
            AgentUndoResult res = await _chatService.UndoLatestAgentActionAsync(runId);
            MiniChatStatusText.Text = res.IsSuccess ? "Ripristinato" : res.Message;
        }
        finally
        {
            _isBusy = false;
            UpdateInputEnabled();
        }
    }

    private async Task RunMiniTurnAsync(Func<Task<ChatTurnResult>> action, string status)
    {
        _isBusy = true;
        UpdateInputEnabled();
        MiniChatSkeleton.Visibility = Visibility.Visible;
        MiniChatStatusText.Text = status;
        try
        {
            ChatTurnResult turn = await action();
            _messages.Add(ChatSectionView.ChatMessageViewItem.From(turn.UserMessage));
            if (turn.AssistantMessage is not null)
            {
                _messages.Add(ChatSectionView.ChatMessageViewItem.From(turn.AssistantMessage));
            }

            if (turn.AgentRun is not null)
            {
                MiniAgentTimeline.UpdateSnapshot(turn.AgentRun);
            }

            if (_messages.Count > 0)
            {
                MiniMessagesList.ScrollIntoView(_messages[^1]);
            }

            MiniChatStatusText.Text = turn.ApiResult.IsSuccess ? "Pronta" : turn.ApiResult.Message;
            TurnCompleted?.Invoke(this, turn);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            MiniChatStatusText.Text = ex.Message;
        }
        finally
        {
            MiniChatSkeleton.Visibility = Visibility.Collapsed;
            _isBusy = false;
            UpdateInputEnabled();
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint hwnd = new WindowInteropHelper(this).Handle;
        int exStyle = GetWindowLong(hwnd, GwlExStyle);
        _ = SetWindowLong(hwnd, GwlExStyle, exStyle | WsExToolWindow);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    public void ForceClose()
    {
        _chatService.AgentProgressChanged -= ChatService_AgentProgressChanged;
        _allowClose = true;
        Close();
    }

    public void ApplySettings(PresenceSettings settings, bool updateVisibility = true)
    {
        _settings = settings.Normalize();
        Topmost = _settings.WidgetTopmost;

        int size = _settings.OrbSize;
        OrbView.Width = size;
        OrbView.Height = size;
        OrbImage.Width = size;
        OrbImage.Height = size;
        OrbHalo.Width = size + 4;
        OrbHalo.Height = size + 4;

        (ScreenRect primary, IReadOnlyList<ScreenRect> all) = GetMonitorWorkAreas();
        WidgetPosition clamped = PresenceLayout.ClampOrbPosition(
            _settings.WidgetLeft,
            _settings.WidgetTop,
            size,
            primary,
            all);
        _orbLeft = clamped.Left;
        _orbTop = clamped.Top;

        if (!_isExpanded)
        {
            ApplyOrbWindowBounds();
        }

        if (updateVisibility)
        {
            if (_settings.WidgetEnabled)
            {
                if (!IsVisible)
                {
                    Show();
                }
            }
            else
            {
                if (_isExpanded)
                {
                    CollapseToOrb(immediate: true);
                }

                if (IsVisible)
                {
                    Hide();
                }
            }
        }
    }

    public void UpdateKillSwitchState(bool isEngaged)
    {
        _isKillSwitchEngaged = isEngaged;
        if (isEngaged)
        {
            OrbHalo.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "GrailDangerBrush");
            OrbShadow.Color = Color.FromRgb(0xEF, 0x44, 0x44);
            OrbView.ToolTip = "Grail — BLOCCATO (Stop emergenza attivo)";
            MiniChatStatusText.Text = "Stop emergenza attivo";
        }
        else
        {
            OrbHalo.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "GrailAccentBrush");
            OrbShadow.Color = Color.FromRgb(0x0E, 0xA5, 0xE9);
            OrbView.ToolTip = "Grail — Clic per aprire la mini-chat, trascina per spostare";
            if (!_isBusy)
            {
                MiniChatStatusText.Text = "Pronta";
            }
        }

        UpdateInputEnabled();
    }

    public void UpdateCopilotEyesVisuals(Grail.Core.Vision.CopilotEyesSnapshot snapshot)
    {
        if (snapshot.IsReading)
        {
            // Iconcina occhi su orbe e mini-chat mentre Grail sta leggendo lo schermo.
            _eyesBadgeHideTimer.Stop();
            ShowEyesBadges(UiStatusPalette.AmberDot, Wpf.Ui.Controls.SymbolRegular.Eye20, "Grail sta usando gli occhi");
            return;
        }

        switch (snapshot.State)
        {
            case Grail.Core.Vision.CopilotEyesState.PausedPrivacy:
                _eyesBadgeHideTimer.Stop();
                ShowEyesBadges(UiStatusPalette.GreenDot, Wpf.Ui.Controls.SymbolRegular.ShieldCheckmark20, "Occhi in pausa privacy");
                break;
            default:
                // Permanenza minima: una lettura puo' durare meno di un secondo,
                // l'iconcina deve restare visibile abbastanza da essere notata.
                if (OrbEyesBadge.Visibility == Visibility.Visible && !_eyesBadgeHideTimer.IsEnabled)
                {
                    _eyesBadgeHideTimer.Start();
                }
                break;
        }
    }

    private void ShowEyesBadges(Brush background, Wpf.Ui.Controls.SymbolRegular symbol, string toolTip)
    {
        OrbEyesBadge.Visibility = Visibility.Visible;
        OrbEyesBadge.Background = background;
        OrbEyesBadgeIcon.Symbol = symbol;
        OrbEyesBadge.ToolTip = toolTip;
        MiniEyesBadge.Visibility = Visibility.Visible;
        MiniEyesBadge.Background = background;
        MiniEyesBadgeIcon.Symbol = symbol;
        MiniEyesBadge.ToolTip = toolTip;
    }

    public void RefreshIfExpanded()
    {
        if (_isExpanded)
        {
            RefreshSessionsSelector();
            ReloadMessages();
        }
    }

    private void RefreshSessionsSelector()
    {
        _suppressSessionSelection = true;
        try
        {
            _sessions.Clear();
            foreach (ChatConversation conv in _chatService.GetConversations(30))
            {
                _sessions.Add(conv);
            }

            string activeId = _getActiveConversationId();
            ChatConversation? selected = _sessions.FirstOrDefault(s => string.Equals(s.Id, activeId, StringComparison.Ordinal));
            MiniSessionComboBox.SelectedItem = selected;
        }
        finally
        {
            _suppressSessionSelection = false;
        }
    }

    private void MiniSessionComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_suppressSessionSelection || MiniSessionComboBox.SelectedItem is not ChatConversation selected)
        {
            return;
        }

        if (string.Equals(selected.Id, _getActiveConversationId(), StringComparison.Ordinal))
        {
            return;
        }

        MiniAgentTimeline.Hide();
        ConversationSelected?.Invoke(this, selected.Id);
        ReloadMessages();
    }

    private void MiniNewSessionButton_Click(object sender, RoutedEventArgs e)
    {
        MiniAgentTimeline.Hide();
        NewConversationRequested?.Invoke(this, EventArgs.Empty);
        RefreshSessionsSelector();
        ReloadMessages();
        if (MiniInputBox.IsEnabled)
        {
            MiniInputBox.Focus();
        }
    }

    public void CollapseIfExpanded()
    {
        if (_isExpanded)
        {
            CollapseToOrb(immediate: true);
        }
    }

    private void ApplyOrbWindowBounds()
    {
        double size = _settings.OrbSize;
        Width = size + (OrbShadowPadding * 2);
        Height = size + (OrbShadowPadding * 2);
        Left = _orbLeft - OrbShadowPadding;
        Top = _orbTop - OrbShadowPadding;
    }

    private void ExpandToMiniChat()
    {
        if (_isExpanded)
        {
            return;
        }

        _isExpanded = true;
        OrbScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        OrbScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        OrbScale.ScaleX = 1.0;
        OrbScale.ScaleY = 1.0;

        ScreenRect workArea = GetWorkAreaForPoint(_orbLeft + (_settings.OrbSize / 2.0), _orbTop + (_settings.OrbSize / 2.0));
        WidgetPosition panelPos = PresenceLayout.ComputeExpandedPanelPosition(
            _orbLeft,
            _orbTop,
            _settings.OrbSize,
            PanelWidth,
            PanelHeight,
            workArea);

        double originX = (_orbLeft + (_settings.OrbSize / 2.0)) >= (workArea.Left + (workArea.Width / 2.0)) ? 1.0 : 0.0;
        double originY = (_orbTop + (_settings.OrbSize / 2.0)) >= (workArea.Top + (workArea.Height / 2.0)) ? 1.0 : 0.0;
        MiniChatView.RenderTransformOrigin = new Point(originX, originY);

        OrbView.Visibility = Visibility.Collapsed;
        MiniChatView.Visibility = Visibility.Visible;

        Width = PanelWidth + (PanelShadowPadding * 2);
        Height = PanelHeight + (PanelShadowPadding * 2);
        Left = panelPos.Left - PanelShadowPadding;
        Top = panelPos.Top - PanelShadowPadding;

        RefreshSessionsSelector();
        ReloadMessages();
        AgentRunSnapshot? latestRun = _chatService.LatestAgentRunSnapshot;
        if (latestRun is not null &&
            string.Equals(latestRun.ConversationId, _getActiveConversationId(), StringComparison.Ordinal) &&
            !(_chatService.IsAgentRunDismissed(latestRun.RunId) &&
              latestRun.Status is not AgentRunStatus.Running and not AgentRunStatus.AwaitingPlanApproval))
        {
            MiniAgentTimeline.UpdateSnapshot(latestRun);
        }
        UpdateInputEnabled();

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(180);
        MiniChatScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.88, 1.0, duration) { EasingFunction = ease });
        MiniChatScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.88, 1.0, duration) { EasingFunction = ease });
        MiniChatView.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });

        Activate();
        if (MiniInputBox.IsEnabled)
        {
            MiniInputBox.Focus();
        }
    }

    private void CollapseToOrb(bool immediate = false)
    {
        if (!_isExpanded)
        {
            return;
        }

        _isExpanded = false;
        MiniSlashCommandPopup.IsOpen = false;

        if (immediate)
        {
            FinishCollapse();
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var duration = TimeSpan.FromMilliseconds(120);
        var fade = new DoubleAnimation(1.0, 0.0, duration) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (!_isExpanded)
            {
                FinishCollapse();
            }
        };

        MiniChatScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, 0.90, duration) { EasingFunction = ease });
        MiniChatScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, 0.90, duration) { EasingFunction = ease });
        MiniChatView.BeginAnimation(OpacityProperty, fade);
    }

    private void FinishCollapse()
    {
        MiniChatView.BeginAnimation(OpacityProperty, null);
        MiniChatScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        MiniChatScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        MiniChatView.Opacity = 1.0;
        MiniChatView.Visibility = Visibility.Collapsed;
        OrbView.Visibility = Visibility.Visible;
        OrbView.Opacity = 0.92;
        ApplyOrbWindowBounds();
    }

    private void ReloadMessages()
    {
        string conversationId = _getActiveConversationId();
        if (string.IsNullOrWhiteSpace(conversationId))
        {
            _messages.Clear();
            return;
        }

        IReadOnlyList<ChatMessage> all = _chatService.GetMessages(conversationId);
        int start = Math.Max(0, all.Count - MaxDisplayedMessages);

        _messages.Clear();
        for (int i = start; i < all.Count; i++)
        {
            _messages.Add(ChatSectionView.ChatMessageViewItem.From(all[i]));
        }

        if (_messages.Count > 0)
        {
            MiniMessagesList.ScrollIntoView(_messages[^1]);
        }
    }

    private void UpdateInputEnabled()
    {
        bool allow = !_isBusy && !_isKillSwitchEngaged && !_chatService.KillSwitch.IsEngaged;
        MiniInputBox.IsEnabled = allow;
        MiniSendButton.IsEnabled = allow;
        MiniMicButton.IsEnabled = !_isKillSwitchEngaged && !_chatService.KillSwitch.IsEngaged;
    }

    public void UpdateVoiceVisuals(VoiceStateSnapshot snapshot)
    {
        bool on = snapshot.State is VoiceSessionState.Connecting or VoiceSessionState.Listening;
        OrbMicBadge.Visibility = Visibility.Visible;
        OrbMicBadge.SetResourceReference(
            System.Windows.Controls.Border.BackgroundProperty,
            on ? "GrailOkSolidBrush" : "GrailDangerSolidBrush");
        if (!_isKillSwitchEngaged)
        {
            OrbHalo.SetResourceReference(
                System.Windows.Shapes.Shape.StrokeProperty,
                on ? "GrailOkTextBrush" : "GrailAccentBrush");
            OrbShadow.Color = on
                ? Color.FromRgb(0x10, 0xB9, 0x81)
                : Color.FromRgb(0x38, 0xBD, 0xF8);
        }
        MiniMicButton.Appearance = on
            ? Wpf.Ui.Controls.ControlAppearance.Success
            : Wpf.Ui.Controls.ControlAppearance.Danger;
        MiniMicButton.Icon = new Wpf.Ui.Controls.SymbolIcon(
            on ? Wpf.Ui.Controls.SymbolRegular.Mic20 : Wpf.Ui.Controls.SymbolRegular.MicOff20);
        MiniMicButton.ToolTip = on
            ? "Microfono acceso (verde): Gemini Live attivo, clicca per fermare (Ctrl+Alt+V)"
            : "Microfono spento (rosso): clicca per avviare Gemini Live (Ctrl+Alt+V)";
        if (!_isBusy && !_isKillSwitchEngaged)
        {
            MiniChatStatusText.Text = on ? "Gemini Live attivo" : "Pronta";
        }
    }

    private void MiniMicButton_Click(object sender, RoutedEventArgs e) =>
        VoiceToggleRequested?.Invoke(this, EventArgs.Empty);

    private async Task SendMessageAsync(string? overrideText = null, string? explicitSkillSlug = null)
    {
        if (_isBusy || _isKillSwitchEngaged || _chatService.KillSwitch.IsEngaged)
        {
            return;
        }

        string text = (overrideText ?? MiniInputBox.Text).Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (overrideText is null && await TryExecuteMiniSlashCommandAsync(text))
        {
            return;
        }

        string conversationId = _getActiveConversationId();
        if (string.IsNullOrWhiteSpace(conversationId))
        {
            MiniChatStatusText.Text = "Nessuna chat attiva.";
            return;
        }

        _isBusy = true;
        UpdateInputEnabled();
        MiniInputBox.Clear();
        MiniChatSkeleton.Visibility = Visibility.Visible;
        MiniChatStatusText.Text = "Invio in corso...";

        try
        {
            ChatTurnResult turn = await _chatService.SendMessageAsync(
                conversationId,
                text,
                new ChatSendOptions(TriggerSource: explicitSkillSlug is null ? "widget" : "slash", ExplicitSkillSlug: explicitSkillSlug));
            _messages.Add(ChatSectionView.ChatMessageViewItem.From(turn.UserMessage));
            if (turn.AssistantMessage is not null)
            {
                _messages.Add(ChatSectionView.ChatMessageViewItem.From(turn.AssistantMessage));
            }

            while (_messages.Count > MaxDisplayedMessages)
            {
                _messages.RemoveAt(0);
            }

            if (_messages.Count > 0)
            {
                MiniMessagesList.ScrollIntoView(_messages[^1]);
            }

            MiniChatStatusText.Text = turn.ApiResult.IsSuccess
                ? "Pronta"
                : turn.ApiResult.Message;
            RefreshSessionsSelector();
            TurnCompleted?.Invoke(this, turn);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            MiniChatStatusText.Text = ex.Message;
        }
        finally
        {
            MiniChatSkeleton.Visibility = Visibility.Collapsed;
            _isBusy = false;
            UpdateInputEnabled();
            if (_isExpanded && MiniInputBox.IsEnabled)
            {
                MiniInputBox.Focus();
            }
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _isExpanded)
        {
            if (MiniSlashCommandPopup.IsOpen)
            {
                e.Handled = true;
                MiniSlashCommandPopup.IsOpen = false;
                return;
            }

            e.Handled = true;
            CollapseToOrb();
        }
    }

    private void OrbView_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_isExpanded)
        {
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(140);
        OrbScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.08, duration) { EasingFunction = ease });
        OrbScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.08, duration) { EasingFunction = ease });
        OrbView.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, duration) { EasingFunction = ease });
    }

    private void OrbView_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_isExpanded || _isDragging)
        {
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(140);
        OrbScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, duration) { EasingFunction = ease });
        OrbScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, duration) { EasingFunction = ease });
        OrbView.BeginAnimation(OpacityProperty, new DoubleAnimation(0.92, duration) { EasingFunction = ease });
    }

    private void OrbView_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isExpanded)
        {
            return;
        }

        _isPointerDown = true;
        _isDragging = false;
        _dragStartScreenPx = WinForms.Control.MousePosition;
        _dragStartOrbLeft = _orbLeft;
        _dragStartOrbTop = _orbTop;
        OrbView.CaptureMouse();
        e.Handled = true;
    }

    private void OrbView_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPointerDown || _isExpanded)
        {
            return;
        }

        Drawing.Point currentPx = WinForms.Control.MousePosition;
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double dx = (currentPx.X - _dragStartScreenPx.X) / Math.Max(0.5, dpi.DpiScaleX);
        double dy = (currentPx.Y - _dragStartScreenPx.Y) / Math.Max(0.5, dpi.DpiScaleY);

        if (!_isDragging && ((dx * dx) + (dy * dy)) >= (DragThresholdDip * DragThresholdDip))
        {
            _isDragging = true;
        }

        if (_isDragging)
        {
            _orbLeft = _dragStartOrbLeft + dx;
            _orbTop = _dragStartOrbTop + dy;
            Left = _orbLeft - OrbShadowPadding;
            Top = _orbTop - OrbShadowPadding;
        }
    }

    private void OrbView_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPointerDown)
        {
            return;
        }

        _isPointerDown = false;
        bool wasDragging = _isDragging;
        _isDragging = false;
        if (OrbView.IsMouseCaptured)
        {
            OrbView.ReleaseMouseCapture();
        }

        e.Handled = true;

        if (wasDragging)
        {
            (ScreenRect primary, IReadOnlyList<ScreenRect> all) = GetMonitorWorkAreas();
            WidgetPosition clamped = PresenceLayout.ClampOrbPosition(_orbLeft, _orbTop, _settings.OrbSize, primary, all);
            _orbLeft = clamped.Left;
            _orbTop = clamped.Top;
            ApplyOrbWindowBounds();
            PositionChanged?.Invoke(this, clamped);
        }
        else
        {
            ExpandToMiniChat();
        }
    }

    private void MiniChatHeader_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
                // Ignore if mouse button released before DragMove started.
            }
        }
    }

    private void OpenFullWindow_Click(object sender, RoutedEventArgs e)
    {
        CollapseToOrb(immediate: true);
        OpenFullWindowRequested?.Invoke(this, EventArgs.Empty);
    }

    private void CloseMiniChat_Click(object sender, RoutedEventArgs e) =>
        CollapseToOrb();

    private void OrbMenuOpenFull_Click(object sender, RoutedEventArgs e) =>
        OpenFullWindowRequested?.Invoke(this, EventArgs.Empty);

    private void OrbMenuHide_Click(object sender, RoutedEventArgs e) =>
        HideWidgetRequested?.Invoke(this, EventArgs.Empty);

    private async void MiniSendButton_Click(object sender, RoutedEventArgs e) =>
        await SendMessageAsync();

    private void MiniInputBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        IReadOnlyList<SlashCommandItem> matches = SlashCommandCatalog.Filter(_chatService.GetAvailableSlashCommands(), MiniInputBox.Text);
        _slashSuggestions.Clear();
        foreach (SlashCommandItem item in matches)
        {
            _slashSuggestions.Add(item);
        }

        if (_slashSuggestions.Count > 0)
        {
            MiniSlashCommandList.SelectedIndex = 0;
            MiniSlashCommandPopup.IsOpen = true;
        }
        else
        {
            MiniSlashCommandPopup.IsOpen = false;
        }
    }

    private void MiniSlashCommandList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (MiniSlashCommandList.SelectedItem is SlashCommandItem item)
        {
            ApplyMiniSlashSuggestion(item, executeIfNoArgs: true);
        }
    }

    private async void ApplyMiniSlashSuggestion(SlashCommandItem item, bool executeIfNoArgs)
    {
        MiniSlashCommandPopup.IsOpen = false;
        if (item.AcceptsArguments || !executeIfNoArgs)
        {
            MiniInputBox.Text = item.Command + " ";
            MiniInputBox.CaretIndex = MiniInputBox.Text.Length;
            MiniInputBox.Focus();
        }
        else
        {
            MiniInputBox.Text = item.Command;
            await SendMessageAsync();
        }
    }

    private async Task<bool> TryExecuteMiniSlashCommandAsync(string text)
    {
        IReadOnlyList<SlashCommandItem> catalog = _chatService.GetAvailableSlashCommands();
        if (!SlashCommandCatalog.TryParse(text, catalog, out SlashCommandItem? command, out string args) || command is null)
        {
            return false;
        }

        MiniSlashCommandPopup.IsOpen = false;
        switch (command.Kind)
        {
            case SlashCommandKind.BuiltInAction:
                MiniInputBox.Clear();
                switch (command.Target)
                {
                    case "report":
                        MiniChatStatusText.Text = "Avvio report...";
                        CaptureReportRequested?.Invoke(this, EventArgs.Empty);
                        return true;
                    case "plan":
                        _chatService.IsManualPlanMode = !_chatService.IsManualPlanMode;
                        MiniChatStatusText.Text = _chatService.IsManualPlanMode ? "Plan mode attivo" : "Plan mode disattivato";
                        return true;
                    case "new":
                        MiniNewSessionButton_Click(this, new RoutedEventArgs());
                        return true;
                    case "rename":
                        string convId = _getActiveConversationId();
                        if (!string.IsNullOrWhiteSpace(args) && _chatService.RenameConversation(convId, args))
                        {
                            RefreshSessionsSelector();
                            MiniChatStatusText.Text = "Sessione rinominata";
                            ConversationSelected?.Invoke(this, convId);
                        }
                        else
                        {
                            MiniChatStatusText.Text = "Usa: /rename Nuovo titolo";
                        }

                        return true;
                    case "help":
                        _messages.Add(new ChatSectionView.ChatMessageViewItem(
                            RoleLabel: "Grail",
                            TimestampText: DateTimeOffset.Now.ToString("HH:mm:ss"),
                            Content: SlashCommandCatalog.BuildHelpMarkdown(catalog),
                            ModelBadgeText: "Grail · Comandi",
                            ModelBadgeVisibility: Visibility.Visible,
                            FallbackReasonText: string.Empty,
                            FallbackReasonVisibility: Visibility.Collapsed,
                            RenderMarkdown: true));
                        if (_messages.Count > 0)
                        {
                            MiniMessagesList.ScrollIntoView(_messages[^1]);
                        }

                        return true;
                }

                break;

            case SlashCommandKind.Navigation:
                // Task 70: /agy apre solo lo stato del ponte; niente delega codice da chat.
                MiniInputBox.Clear();
                if (!string.IsNullOrWhiteSpace(command.Target))
                {
                    OpenSectionRequested?.Invoke(this, command.Target);
                    return true;
                }

                break;

            case SlashCommandKind.PromptTemplate:
                string mapped = command.Command.Equals("/away", StringComparison.OrdinalIgnoreCase) &&
                                args.Equals("off", StringComparison.OrdinalIgnoreCase)
                    ? "disattiva modalità assenza"
                    : (command.Target ?? text);
                MiniInputBox.Clear();
                await SendMessageAsync(mapped);
                return true;

            case SlashCommandKind.Skill:
                string skillPrompt = string.IsNullOrWhiteSpace(args)
                    ? $"Usa la skill '{command.Target}' e spiegami come procedere."
                    : $"Usa la skill '{command.Target}': {args}";
                MiniInputBox.Clear();
                // Task 77: slug esplicito => istruzioni complete nel prompt, anche emergency quota.
                await SendMessageAsync(skillPrompt, explicitSkillSlug: command.Target);
                return true;
        }

        return false;
    }

    private async void MiniInputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (MiniSlashCommandPopup.IsOpen && _slashSuggestions.Count > 0)
        {
            if (e.Key == Key.Down)
            {
                e.Handled = true;
                MiniSlashCommandList.SelectedIndex = (MiniSlashCommandList.SelectedIndex + 1) % _slashSuggestions.Count;
                MiniSlashCommandList.ScrollIntoView(MiniSlashCommandList.SelectedItem);
                return;
            }

            if (e.Key == Key.Up)
            {
                e.Handled = true;
                MiniSlashCommandList.SelectedIndex = (MiniSlashCommandList.SelectedIndex - 1 + _slashSuggestions.Count) % _slashSuggestions.Count;
                MiniSlashCommandList.ScrollIntoView(MiniSlashCommandList.SelectedItem);
                return;
            }

            if (e.Key == Key.Tab)
            {
                e.Handled = true;
                if (MiniSlashCommandList.SelectedItem is SlashCommandItem tabItem)
                {
                    ApplyMiniSlashSuggestion(tabItem, executeIfNoArgs: false);
                }

                return;
            }

            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                if (MiniSlashCommandList.SelectedItem is SlashCommandItem enterItem)
                {
                    ApplyMiniSlashSuggestion(enterItem, executeIfNoArgs: true);
                }

                return;
            }
        }

        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            await SendMessageAsync();
        }
    }

    private ScreenRect GetWorkAreaForPoint(double dipX, double dipY)
    {
        (ScreenRect primary, IReadOnlyList<ScreenRect> all) = GetMonitorWorkAreas();
        ScreenRect best = primary;
        double bestDistSq = double.PositiveInfinity;

        foreach (ScreenRect area in all)
        {
            double nx = Math.Clamp(dipX, area.Left, area.Right);
            double ny = Math.Clamp(dipY, area.Top, area.Bottom);
            double dx = dipX - nx;
            double dy = dipY - ny;
            double distSq = (dx * dx) + (dy * dy);
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                best = area;
            }
        }

        return best;
    }

    private (ScreenRect Primary, IReadOnlyList<ScreenRect> All) GetMonitorWorkAreas()
    {
        Rect sysPrimary = SystemParameters.WorkArea;
        var primary = new ScreenRect(sysPrimary.Left, sysPrimary.Top, sysPrimary.Width, sysPrimary.Height);
        var list = new List<ScreenRect>();

        try
        {
            DpiScale fallbackDpi = VisualTreeHelper.GetDpi(this);
            foreach (WinForms.Screen screen in WinForms.Screen.AllScreens)
            {
                Drawing.Rectangle wa = screen.WorkingArea;
                (double scaleX, double scaleY) = GetMonitorDpiScale(wa, fallbackDpi);
                var rect = new ScreenRect(
                    wa.Left / scaleX,
                    wa.Top / scaleY,
                    wa.Width / scaleX,
                    wa.Height / scaleY);
                if (rect.IsValid)
                {
                    list.Add(rect);
                    if (screen.Primary)
                    {
                        primary = rect;
                    }
                }
            }
        }
        catch
        {
            // Fall back to SystemParameters.WorkArea.
        }

        if (list.Count == 0)
        {
            list.Add(primary);
        }

        return (primary, list);
    }

    private static (double ScaleX, double ScaleY) GetMonitorDpiScale(Drawing.Rectangle area, DpiScale fallback)
    {
        try
        {
            var pt = new NativePoint { X = area.Left + (area.Width / 2), Y = area.Top + (area.Height / 2) };
            nint monitor = MonitorFromPoint(pt, MonitorDefaultToNearest);
            if (monitor != 0 && GetDpiForMonitor(monitor, MdtEffectiveDpi, out uint dpiX, out uint dpiY) == 0 && dpiX >= 96 && dpiY >= 96)
            {
                return (dpiX / 96.0, dpiY / 96.0);
            }
        }
        catch
        {
            // shcore unavailable or unsupported: use fallback DPI.
        }

        return (Math.Max(1.0, fallback.DpiScaleX), Math.Max(1.0, fallback.DpiScaleY));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(nint hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(nint hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(NativePoint pt, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint hmonitor, int dpiType, out uint dpiX, out uint dpiY);
}
