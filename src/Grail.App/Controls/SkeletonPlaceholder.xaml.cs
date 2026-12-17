using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Grail.App.Controls;

/// <summary>
/// Segnaposto animato (shimmer skeleton) mostrato durante l'attesa di risposte Gemini o AGY.
/// Non blocca mai l'intera finestra.
/// </summary>
public partial class SkeletonPlaceholder : UserControl
{
    public static readonly DependencyProperty CaptionProperty = DependencyProperty.Register(
        nameof(Caption),
        typeof(string),
        typeof(SkeletonPlaceholder),
        new PropertyMetadata("Risposta in arrivo...", OnCaptionChanged));

    public string Caption
    {
        get => (string)GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    public SkeletonPlaceholder()
    {
        InitializeComponent();
        Loaded += (_, _) => UpdateShimmerState();
        Unloaded += (_, _) => StopShimmer();
        IsVisibleChanged += (_, _) => UpdateShimmerState();
    }

    private void UpdateShimmerState()
    {
        if (IsLoaded && IsVisible)
        {
            StartShimmer();
        }
        else
        {
            StopShimmer();
        }
    }

    private void StartShimmer()
    {
        // Animate the transform object directly: a Storyboard.TargetName inside a
        // ResourceDictionary is not in the control name scope and crashes on load.
        if (Resources["ShimmerBrush"] is LinearGradientBrush { RelativeTransform: TranslateTransform transform })
        {
            var animation = new DoubleAnimation(-1.2, 1.2, TimeSpan.FromSeconds(1.35))
            {
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            transform.BeginAnimation(TranslateTransform.XProperty, animation);
        }
    }

    private void StopShimmer()
    {
        if (Resources["ShimmerBrush"] is LinearGradientBrush { RelativeTransform: TranslateTransform transform })
        {
            transform.BeginAnimation(TranslateTransform.XProperty, null);
        }
    }

    private static void OnCaptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SkeletonPlaceholder control)
        {
            control.CaptionText.Text = e.NewValue as string ?? "Risposta in arrivo...";
        }
    }
}

