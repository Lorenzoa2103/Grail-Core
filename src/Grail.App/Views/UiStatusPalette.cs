using System.Windows.Media;
using Wpf.Ui.Appearance;

namespace Grail.App.Views;

internal enum StatusDotTone
{
    Green,
    Red,
    Amber,
    Gray
}

internal static class UiStatusPalette
{
    private static bool IsDark => ApplicationThemeManager.GetAppTheme() == ApplicationTheme.Dark;

    // Translucent semantic fills that adapt cleanly on both Light and Dark Fluent/Mica surfaces.
    public static readonly SolidColorBrush GreenBg = Freeze(0x28, 0x10, 0xB9, 0x81);
    public static readonly SolidColorBrush GreenBorder = Freeze(0x70, 0x34, 0xD3, 0x99);
    public static readonly SolidColorBrush GreenDot = Freeze(0xFF, 0x10, 0xB9, 0x81);
    public static SolidColorBrush GreenText => IsDark ? GreenTextDark : GreenTextLight;
    private static readonly SolidColorBrush GreenTextLight = Freeze(0xFF, 0x04, 0x78, 0x57);
    private static readonly SolidColorBrush GreenTextDark = Freeze(0xFF, 0x6E, 0xE7, 0xB7);

    public static readonly SolidColorBrush RedBg = Freeze(0x28, 0xEF, 0x44, 0x44);
    public static readonly SolidColorBrush RedBorder = Freeze(0x70, 0xF8, 0x71, 0x71);
    public static readonly SolidColorBrush RedDot = Freeze(0xFF, 0xEF, 0x44, 0x44);
    public static SolidColorBrush RedText => IsDark ? RedTextDark : RedTextLight;
    private static readonly SolidColorBrush RedTextLight = Freeze(0xFF, 0xB9, 0x1C, 0x1C);
    private static readonly SolidColorBrush RedTextDark = Freeze(0xFF, 0xFC, 0xA5, 0xA5);

    public static readonly SolidColorBrush AmberBg = Freeze(0x26, 0xF5, 0x9E, 0x0B);
    public static readonly SolidColorBrush AmberBorder = Freeze(0x6E, 0xFB, 0xBF, 0x24);
    public static readonly SolidColorBrush AmberDot = Freeze(0xFF, 0xF5, 0x9E, 0x0B);
    public static SolidColorBrush AmberText => IsDark ? AmberTextDark : AmberTextLight;
    private static readonly SolidColorBrush AmberTextLight = Freeze(0xFF, 0xB4, 0x53, 0x09);
    private static readonly SolidColorBrush AmberTextDark = Freeze(0xFF, 0xFD, 0xE6, 0x8A);

    public static readonly SolidColorBrush GrayBg = Freeze(0x20, 0x94, 0xA3, 0xB8);
    public static readonly SolidColorBrush GrayBorder = Freeze(0x4D, 0x94, 0xA3, 0xB8);
    public static readonly SolidColorBrush GrayDot = Freeze(0xFF, 0x94, 0xA3, 0xB8);
    public static SolidColorBrush GrayText => IsDark ? GrayTextDark : GrayTextLight;
    private static readonly SolidColorBrush GrayTextLight = Freeze(0xFF, 0x47, 0x55, 0x69);
    private static readonly SolidColorBrush GrayTextDark = Freeze(0xFF, 0xCB, 0xD5, 0xE1);

    public static readonly SolidColorBrush KillSwitchReady = Freeze(0xFF, 0xDC, 0x26, 0x26);
    public static readonly SolidColorBrush KillSwitchEngaged = Freeze(0xFF, 0x04, 0x78, 0x57);

    public static readonly SolidColorBrush NavActiveBg = Freeze(0x1E, 0x03, 0x69, 0xA1);
    public static readonly SolidColorBrush NavActiveBorder = Freeze(0x52, 0x03, 0x69, 0xA1);

    private static SolidColorBrush Freeze(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}
