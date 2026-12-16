using System.Windows.Media;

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
    public static readonly SolidColorBrush GreenBg = Freeze(0xE8, 0xF5, 0xE9);
    public static readonly SolidColorBrush GreenBorder = Freeze(0xA5, 0xD6, 0xA7);
    public static readonly SolidColorBrush GreenDot = Freeze(0x2E, 0x7D, 0x32);
    public static readonly SolidColorBrush GreenText = Freeze(0x1B, 0x5E, 0x20);

    public static readonly SolidColorBrush RedBg = Freeze(0xFF, 0xEB, 0xEE);
    public static readonly SolidColorBrush RedBorder = Freeze(0xEF, 0x9A, 0x9A);
    public static readonly SolidColorBrush RedDot = Freeze(0xC6, 0x28, 0x28);
    public static readonly SolidColorBrush RedText = Freeze(0xB7, 0x1C, 0x1C);

    public static readonly SolidColorBrush AmberBg = Freeze(0xFF, 0xF8, 0xE1);
    public static readonly SolidColorBrush AmberBorder = Freeze(0xFF, 0xE0, 0x82);
    public static readonly SolidColorBrush AmberDot = Freeze(0xF9, 0xA8, 0x25);
    public static readonly SolidColorBrush AmberText = Freeze(0x8D, 0x6E, 0x00);

    public static readonly SolidColorBrush GrayBg = Freeze(0xF1, 0xF3, 0xF5);
    public static readonly SolidColorBrush GrayBorder = Freeze(0xD0, 0xD7, 0xDE);
    public static readonly SolidColorBrush GrayDot = Freeze(0x9E, 0x9E, 0x9E);
    public static readonly SolidColorBrush GrayText = Freeze(0x49, 0x50, 0x57);

    public static readonly SolidColorBrush KillSwitchReady = Freeze(0xB7, 0x1C, 0x1C);
    public static readonly SolidColorBrush KillSwitchEngaged = Freeze(0x2E, 0x7D, 0x32);

    public static readonly SolidColorBrush NavActiveBg = Freeze(0xE3, 0xF2, 0xFD);
    public static readonly SolidColorBrush NavActiveBorder = Freeze(0x90, 0xCA, 0xF9);
    public static readonly SolidColorBrush NavActiveText = Freeze(0x0D, 0x47, 0xA1);
    public static readonly SolidColorBrush NavInactiveText = Freeze(0x2B, 0x31, 0x37);

    private static SolidColorBrush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

