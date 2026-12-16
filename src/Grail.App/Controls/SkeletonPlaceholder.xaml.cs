using System.Windows;
using System.Windows.Controls;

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
    }

    private static void OnCaptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SkeletonPlaceholder control)
        {
            control.CaptionText.Text = e.NewValue as string ?? "Risposta in arrivo...";
        }
    }
}

