using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Grail.App.Controls;

/// <summary>
/// Pulsante per azioni distruttive con conferma a pressione prolungata (hold-to-confirm, default 1s).
/// Un clic rapido o un rilascio anticipato annulla l'azione senza eseguirla.
/// </summary>
public class HoldToConfirmButton : Button
{
    public static readonly DependencyProperty HoldDurationProperty = DependencyProperty.Register(
        nameof(HoldDuration),
        typeof(TimeSpan),
        typeof(HoldToConfirmButton),
        new PropertyMetadata(TimeSpan.FromSeconds(1), OnHoldDurationChanged));

    public static readonly DependencyProperty ShowHoldHintProperty = DependencyProperty.Register(
        nameof(ShowHoldHint),
        typeof(bool),
        typeof(HoldToConfirmButton),
        new PropertyMetadata(true));

    public static readonly DependencyProperty HoldProgressProperty = DependencyProperty.Register(
        nameof(HoldProgress),
        typeof(double),
        typeof(HoldToConfirmButton),
        new PropertyMetadata(0d, OnHoldProgressChanged));

    public static readonly DependencyProperty IsHoldingProperty = DependencyProperty.Register(
        nameof(IsHolding),
        typeof(bool),
        typeof(HoldToConfirmButton),
        new PropertyMetadata(false));

    public static readonly RoutedEvent HoldConfirmedEvent = EventManager.RegisterRoutedEvent(
        nameof(HoldConfirmed),
        RoutingStrategy.Bubble,
        typeof(RoutedEventHandler),
        typeof(HoldToConfirmButton));

    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _stopwatch = new();
    private ScaleTransform? _progressScale;
    private bool _triggeredDuringCurrentHold;

    public TimeSpan HoldDuration
    {
        get => (TimeSpan)GetValue(HoldDurationProperty);
        set => SetValue(HoldDurationProperty, value);
    }

    public bool ShowHoldHint
    {
        get => (bool)GetValue(ShowHoldHintProperty);
        set => SetValue(ShowHoldHintProperty, value);
    }

    public double HoldProgress
    {
        get => (double)GetValue(HoldProgressProperty);
        private set => SetValue(HoldProgressProperty, value);
    }

    public bool IsHolding
    {
        get => (bool)GetValue(IsHoldingProperty);
        private set => SetValue(IsHoldingProperty, value);
    }

    public event RoutedEventHandler HoldConfirmed
    {
        add => AddHandler(HoldConfirmedEvent, value);
        remove => RemoveHandler(HoldConfirmedEvent, value);
    }

    static HoldToConfirmButton()
    {
        DefaultStyleKeyProperty.OverrideMetadata(
            typeof(HoldToConfirmButton),
            new FrameworkPropertyMetadata(typeof(HoldToConfirmButton)));
    }

    private bool _hasCustomToolTip;

    public HoldToConfirmButton()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _timer.Tick += Timer_Tick;
        UpdateDefaultToolTip();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ToolTipProperty && !_updatingDefaultToolTip)
        {
            _hasCustomToolTip = true;
        }
    }

    private bool _updatingDefaultToolTip;

    private static void OnHoldDurationChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is HoldToConfirmButton btn)
        {
            btn.UpdateDefaultToolTip();
        }
    }

    private void UpdateDefaultToolTip()
    {
        if (_hasCustomToolTip)
        {
            return;
        }

        _updatingDefaultToolTip = true;
        try
        {
            string sec = HoldDuration.TotalSeconds.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture);
            ToolTip = $"Tieni premuto per {sec}s per confermare. Rilascia prima per annullare.";
        }
        finally
        {
            _updatingDefaultToolTip = false;
        }
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _progressScale = GetTemplateChild("PART_ProgressScale") as ScaleTransform;
        UpdateProgressVisual(HoldProgress);
    }

    /// <summary>
    /// Blocca il clic standard: l'azione parte solo dopo aver tenuto premuto per tutta la durata.
    /// </summary>
    protected override void OnClick()
    {
        // Intentionally suppressed; confirmation fires via HoldConfirmed after HoldDuration.
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        if (!IsEnabled)
        {
            return;
        }

        BeginHold();
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        CancelHold();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        CancelHold();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if ((e.Key == Key.Space || e.Key == Key.Enter) && !e.IsRepeat && IsEnabled)
        {
            e.Handled = true;
            BeginHold();
            return;
        }

        base.OnPreviewKeyDown(e);
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        if (e.Key == Key.Space || e.Key == Key.Enter)
        {
            e.Handled = true;
            CancelHold();
            return;
        }

        base.OnPreviewKeyUp(e);
    }

    /// <summary>
    /// Helper deterministico (usabile anche dai test) per calcolare il progresso normalizzato.
    /// </summary>
    public static double ComputeProgress(TimeSpan elapsed, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            return 1.0;
        }

        double ratio = elapsed.TotalMilliseconds / duration.TotalMilliseconds;
        return Math.Clamp(ratio, 0.0, 1.0);
    }

    private void BeginHold()
    {
        _triggeredDuringCurrentHold = false;
        IsHolding = true;
        HoldProgress = 0d;
        _stopwatch.Restart();
        _timer.Start();
    }

    private void CancelHold()
    {
        if (!_timer.IsEnabled && !IsHolding && HoldProgress <= 0d)
        {
            return;
        }

        _timer.Stop();
        _stopwatch.Reset();
        IsHolding = false;
        HoldProgress = 0d;
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        double progress = ComputeProgress(_stopwatch.Elapsed, HoldDuration);
        HoldProgress = progress;

        if (progress >= 1.0 && !_triggeredDuringCurrentHold)
        {
            _triggeredDuringCurrentHold = true;
            _timer.Stop();
            _stopwatch.Reset();
            IsHolding = false;
            HoldProgress = 0d;

            if (IsMouseCaptured)
            {
                ReleaseMouseCapture();
            }

            RaiseEvent(new RoutedEventArgs(HoldConfirmedEvent, this));
            if (Command?.CanExecute(CommandParameter) == true)
            {
                Command.Execute(CommandParameter);
            }
        }
    }

    private static void OnHoldProgressChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is HoldToConfirmButton btn)
        {
            btn.UpdateProgressVisual((double)e.NewValue);
        }
    }

    private void UpdateProgressVisual(double progress)
    {
        if (_progressScale is not null)
        {
            _progressScale.ScaleX = Math.Clamp(progress, 0d, 1d);
        }
    }
}

