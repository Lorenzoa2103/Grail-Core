using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Grail.App.Controls;

/// <summary>
/// Toggle switch moderno con effetto squash-and-stretch del pallino durante lo scorrimento.
/// Eredita da CheckBox per mantenere piena compatibilita con IsChecked, Click e binding.
/// </summary>
public class SquashToggleSwitch : CheckBox
{
    private const double OffOffset = 0d;
    private const double OnOffset = 20d;

    private Border? _track;
    private Border? _thumb;
    private TranslateTransform? _thumbTranslate;
    private ScaleTransform? _thumbScale;

    static SquashToggleSwitch()
    {
        DefaultStyleKeyProperty.OverrideMetadata(
            typeof(SquashToggleSwitch),
            new FrameworkPropertyMetadata(typeof(SquashToggleSwitch)));
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _track = GetTemplateChild("PART_Track") as Border;
        _thumb = GetTemplateChild("PART_Thumb") as Border;
        _thumbTranslate = GetTemplateChild("PART_ThumbTranslate") as TranslateTransform;
        _thumbScale = GetTemplateChild("PART_ThumbScale") as ScaleTransform;

        ApplyVisualState(animate: false);
    }

    protected override void OnChecked(RoutedEventArgs e)
    {
        base.OnChecked(e);
        ApplyVisualState(animate: true);
    }

    protected override void OnUnchecked(RoutedEventArgs e)
    {
        base.OnUnchecked(e);
        ApplyVisualState(animate: true);
    }

    protected override void OnPreviewMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        AnimatePressSquash(pressed: true);
    }

    protected override void OnPreviewMouseLeftButtonUp(System.Windows.Input.MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        AnimatePressSquash(pressed: false);
    }

    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        AnimatePressSquash(pressed: false);
    }

    private void AnimatePressSquash(bool pressed)
    {
        if (_thumbScale is null)
        {
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(110);
        _thumbScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(pressed ? 1.18 : 1.0, duration) { EasingFunction = ease });
        _thumbScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(pressed ? 0.88 : 1.0, duration) { EasingFunction = ease });
    }

    private void ApplyVisualState(bool animate)
    {
        bool isOn = IsChecked == true;
        double targetX = isOn ? OnOffset : OffOffset;

        if (_track is not null)
        {
            _track.SetResourceReference(
                Border.BackgroundProperty,
                isOn ? "GrailAccentBrush" : "GrailToggleTrackOffBrush");
            _track.SetResourceReference(
                Border.BorderBrushProperty,
                isOn ? "GrailAccentBrush" : "GrailToggleTrackBorderBrush");
        }

        if (_thumbTranslate is null || _thumbScale is null)
        {
            return;
        }

        if (!animate)
        {
            _thumbTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            _thumbScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _thumbScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _thumbTranslate.X = targetX;
            _thumbScale.ScaleX = 1.0;
            _thumbScale.ScaleY = 1.0;
            return;
        }

        // Slide animation with smooth cubic easing
        var slideAnim = new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        };
        _thumbTranslate.BeginAnimation(TranslateTransform.XProperty, slideAnim);

        // Squash-and-stretch keyframes: stretch horizontally mid-flight, slight bounce, settle to 1.0
        var scaleXAnim = new DoubleAnimationUsingKeyFrames();
        scaleXAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.42, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(105)), new CubicEase { EasingMode = EasingMode.EaseOut }));
        scaleXAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0.92, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(200)), new CubicEase { EasingMode = EasingMode.EaseInOut }));
        scaleXAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(270)), new CubicEase { EasingMode = EasingMode.EaseOut }));

        var scaleYAnim = new DoubleAnimationUsingKeyFrames();
        scaleYAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0.78, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(105)), new CubicEase { EasingMode = EasingMode.EaseOut }));
        scaleYAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.06, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(200)), new CubicEase { EasingMode = EasingMode.EaseInOut }));
        scaleYAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(270)), new CubicEase { EasingMode = EasingMode.EaseOut }));

        _thumbScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleXAnim);
        _thumbScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleYAnim);
    }
}

