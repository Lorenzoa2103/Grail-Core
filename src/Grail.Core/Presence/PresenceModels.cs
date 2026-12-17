namespace Grail.Core.Presence;

/// <summary>
/// User preferences for the JARVIS floating orb widget and desktop presence.
/// Persisted locally outside the repository in %LOCALAPPDATA%\Grail\presence_config.json (zero secrets).
/// </summary>
public sealed record PresenceSettings
{
    public const int MinOrbSize = 40;
    public const int MaxOrbSize = 96;
    public const int DefaultOrbSize = 56;

    public static PresenceSettings Default => new();

    public bool WidgetEnabled { get; init; } = true;
    public int OrbSize { get; init; } = DefaultOrbSize;
    public bool WidgetTopmost { get; init; } = true;
    public double? WidgetLeft { get; init; }
    public double? WidgetTop { get; init; }

    public PresenceSettings Normalize()
    {
        int clampedSize = Math.Clamp(OrbSize, MinOrbSize, MaxOrbSize);
        double? left = WidgetLeft is double l && double.IsFinite(l) ? Math.Round(l, 1) : null;
        double? top = WidgetTop is double t && double.IsFinite(t) ? Math.Round(t, 1) : null;

        return this with
        {
            OrbSize = clampedSize,
            WidgetLeft = left,
            WidgetTop = top
        };
    }
}

public readonly record struct ScreenRect(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
    public bool IsValid => double.IsFinite(Left) && double.IsFinite(Top) && Width > 0 && Height > 0;
}

public readonly record struct WidgetPosition(double Left, double Top);

/// <summary>
/// Pure DPI-independent layout helpers for clamping the floating orb and placing its expanded mini-chat
/// inside visible monitor work areas (including multi-monitor setups).
/// </summary>
public static class PresenceLayout
{
    public static WidgetPosition ClampOrbPosition(
        double? savedLeft,
        double? savedTop,
        double orbSize,
        ScreenRect primaryWorkArea,
        IReadOnlyList<ScreenRect>? allWorkAreas = null,
        double margin = 20)
    {
        double size = Math.Clamp(double.IsFinite(orbSize) ? orbSize : PresenceSettings.DefaultOrbSize, PresenceSettings.MinOrbSize, PresenceSettings.MaxOrbSize);
        double safeMargin = Math.Max(0, margin);

        if (!primaryWorkArea.IsValid)
        {
            return new WidgetPosition(safeMargin, safeMargin);
        }

        if (savedLeft is not double left || savedTop is not double top || !double.IsFinite(left) || !double.IsFinite(top))
        {
            double defaultLeft = primaryWorkArea.Right - size - safeMargin;
            double defaultTop = primaryWorkArea.Bottom - size - safeMargin;
            return ClampToRect(defaultLeft, defaultTop, size, size, primaryWorkArea, 0);
        }

        ScreenRect target = primaryWorkArea;
        if (allWorkAreas is { Count: > 0 })
        {
            double cx = left + (size / 2.0);
            double cy = top + (size / 2.0);
            double bestDistanceSq = double.PositiveInfinity;

            foreach (ScreenRect area in allWorkAreas)
            {
                if (!area.IsValid)
                {
                    continue;
                }

                double nearestX = Math.Clamp(cx, area.Left, area.Right);
                double nearestY = Math.Clamp(cy, area.Top, area.Bottom);
                double dx = cx - nearestX;
                double dy = cy - nearestY;
                double distSq = (dx * dx) + (dy * dy);
                if (distSq < bestDistanceSq)
                {
                    bestDistanceSq = distSq;
                    target = area;
                }
            }
        }

        return ClampToRect(left, top, size, size, target, 0);
    }

    public static WidgetPosition ComputeExpandedPanelPosition(
        double orbLeft,
        double orbTop,
        double orbSize,
        double panelWidth,
        double panelHeight,
        ScreenRect workArea,
        double margin = 12)
    {
        if (!workArea.IsValid)
        {
            return new WidgetPosition(Math.Max(0, orbLeft), Math.Max(0, orbTop));
        }

        double safeMargin = Math.Max(0, margin);
        double orbCenterX = orbLeft + (orbSize / 2.0);
        double orbCenterY = orbTop + (orbSize / 2.0);
        double areaMidX = workArea.Left + (workArea.Width / 2.0);
        double areaMidY = workArea.Top + (workArea.Height / 2.0);

        bool alignRight = orbCenterX >= areaMidX;
        bool openUpwards = orbCenterY >= areaMidY;

        double left = alignRight
            ? orbLeft + orbSize - panelWidth
            : orbLeft;
        double top = openUpwards
            ? orbTop + orbSize - panelHeight
            : orbTop;

        return ClampToRect(left, top, panelWidth, panelHeight, workArea, safeMargin);
    }

    private static WidgetPosition ClampToRect(double left, double top, double width, double height, ScreenRect area, double margin)
    {
        double minLeft = area.Left + margin;
        double maxLeft = area.Right - width - margin;
        double minTop = area.Top + margin;
        double maxTop = area.Bottom - height - margin;

        double clampedLeft = maxLeft >= minLeft ? Math.Clamp(left, minLeft, maxLeft) : area.Left;
        double clampedTop = maxTop >= minTop ? Math.Clamp(top, minTop, maxTop) : area.Top;
        return new WidgetPosition(Math.Round(clampedLeft, 1), Math.Round(clampedTop, 1));
    }
}
