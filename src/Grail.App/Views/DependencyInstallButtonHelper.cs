using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Grail.Core.Integrations;
using Wpf.Ui.Controls;

namespace Grail.App.Views;

/// <summary>
/// Applies uniform visual state to dependency Install buttons:
/// - NotInstalled: enabled primary button
/// - InstalledOk: grey unclickable button with green checkmark
/// - Corrupted / OutOfDate: grey unclickable button with red X and reason tooltip
/// </summary>
public static class DependencyInstallButtonHelper
{
    private static readonly SolidColorBrush NeutralGreyBg = new(Color.FromArgb(0x28, 0x64, 0x74, 0x8B));
    private static readonly SolidColorBrush NeutralGreyBorder = new(Color.FromArgb(0x55, 0x64, 0x74, 0x8B));
    private static readonly SolidColorBrush ErrorGreyBorder = new(Color.FromArgb(0x66, 0xDC, 0x26, 0x26));
    private static readonly SolidColorBrush GreenIconBrush = new(Color.FromRgb(0x16, 0xA3, 0x4A));
    private static readonly SolidColorBrush RedIconBrush = new(Color.FromRgb(0xDC, 0x26, 0x26));

    public static void Apply(Wpf.Ui.Controls.Button button, DependencyHealthResult health, string defaultLabel)
    {
        ArgumentNullException.ThrowIfNull(button);
        ArgumentNullException.ThrowIfNull(health);

        switch (health.State)
        {
            case DependencyInstallState.InstalledOk:
                button.IsEnabled = false;
                button.Appearance = ControlAppearance.Secondary;
                button.Background = NeutralGreyBg;
                button.BorderBrush = NeutralGreyBorder;
                button.Content = BuildIconLabel(
                    SymbolRegular.CheckmarkCircle20,
                    GreenIconBrush,
                    string.IsNullOrWhiteSpace(health.Version) ? "Installato" : $"Installato (v{health.Version})");
                button.ToolTip = string.IsNullOrWhiteSpace(health.Reason) ? "Strumento installato e pronto." : health.Reason;
                break;

            case DependencyInstallState.Corrupted:
            case DependencyInstallState.OutOfDate:
                button.IsEnabled = false;
                button.Appearance = ControlAppearance.Secondary;
                button.Background = NeutralGreyBg;
                button.BorderBrush = ErrorGreyBorder;
                button.Content = BuildIconLabel(
                    SymbolRegular.DismissCircle20,
                    RedIconBrush,
                    health.State == DependencyInstallState.Corrupted ? "Installazione corrotta" : "Versione obsoleta");
                button.ToolTip = health.Reason;
                break;

            default:
                button.IsEnabled = true;
                button.Appearance = ControlAppearance.Primary;
                button.ClearValue(Control.BackgroundProperty);
                button.ClearValue(Control.BorderBrushProperty);
                button.Content = defaultLabel;
                button.ToolTip = string.IsNullOrWhiteSpace(health.Reason) ? defaultLabel : health.Reason;
                break;
        }
    }

    private static StackPanel BuildIconLabel(SymbolRegular symbol, Brush iconBrush, string text)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(new SymbolIcon
        {
            Symbol = symbol,
            Filled = true,
            FontSize = 16,
            Foreground = iconBrush,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        panel.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center
        });
        return panel;
    }
}
