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
    // Translucent semantic fills that adapt cleanly on both Light and Dark Fluent/Mica surfaces.
    public static readonly SolidColorBrush GreenBg = Freeze(0x28, 0x22, 0xC5, 0x5E);
    public static readonly SolidColorBrush GreenBorder = Freeze(0x66, 0x22, 0xC5, 0x5E);
    public static readonly SolidColorBrush GreenDot = Freeze(0xFF, 0x22, 0xC5, 0x5E);
    public static readonly SolidColorBrush GreenText = Freeze(0xFF, 0x16, 0xA3, 0x4A);

    public static readonly SolidColorBrush RedBg = Freeze(0x26, 0xEF, 0x44, 0x44);
    public static readonly SolidColorBrush RedBorder = Freeze(0x66, 0xEF, 0x44, 0x44);
    public static readonly SolidColorBrush RedDot = Freeze(0xFF, 0xEF, 0x44, 0x44);
    public static readonly SolidColorBrush RedText = Freeze(0xFF, 0xDC, 0x26, 0x26);

    public static readonly SolidColorBrush AmberBg = Freeze(0x26, 0xF5, 0x9E, 0x0B);
    public static readonly SolidColorBrush AmberBorder = Freeze(0x66, 0xF5, 0x9E, 0x0B);
    public static readonly SolidColorBrush AmberDot = Freeze(0xFF, 0xF5, 0x9E, 0x0B);
    public static readonly SolidColorBrush AmberText = Freeze(0xFF, 0xD9, 0x77, 0x06);

    public static readonly SolidColorBrush GrayBg = Freeze(0x20, 0x94, 0xA3, 0xB8);
    public static readonly SolidColorBrush GrayBorder = Freeze(0x4D, 0x94, 0xA3, 0xB8);
    public static readonly SolidColorBrush GrayDot = Freeze(0xFF, 0x94, 0xA3, 0xB8);
    public static readonly SolidColorBrush GrayText = Freeze(0xFF, 0x64, 0x74, 0x8B);

    public static readonly SolidColorBrush KillSwitchReady = Freeze(0xFF, 0xDC, 0x26, 0x26);
    public static readonly SolidColorBrush KillSwitchEngaged = Freeze(0xFF, 0x16, 0xA3, 0x4A);

    public static readonly SolidColorBrush NavActiveBg = Freeze(0x24, 0x25, 0x63, 0xEB);
    public static readonly SolidColorBrush NavActiveBorder = Freeze(0x66, 0x3B, 0x82, 0xF6);

    private static SolidColorBrush Freeze(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}
