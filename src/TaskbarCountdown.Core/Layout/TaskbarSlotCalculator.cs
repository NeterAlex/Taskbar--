using TaskbarCountdown.Core.Models;

namespace TaskbarCountdown.Core.Layout;

public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Math.Max(0, Right - Left);
    public int Height => Math.Max(0, Bottom - Top);
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public bool IntersectsHorizontal(int x1, int x2) => !IsEmpty && Left < x2 && Right > x1;
}

public sealed record TaskbarLayoutSnapshot
{
    public required PixelRect TaskbarScreenRect { get; init; }
    public required PixelRect MonitorScreenRect { get; init; }
    public required double DpiScale { get; init; }
    public required bool IsCenteredTaskbar { get; init; }
    public required bool IsAutoHide { get; init; }
    public required bool IsWin11XamlTaskbar { get; init; }
    public PixelRect? TrayAreaRect { get; init; }
    public PixelRect? AppButtonsBounds { get; init; }
    public PixelRect? LeftReservedBounds { get; init; }
    public PixelRect? RightWidgetsBounds { get; init; }
}

public readonly record struct TaskbarPlacementResult(
    int ScreenX,
    int ScreenY,
    int RelativeX,
    int RelativeY,
    int Width,
    int Height,
    bool UseCompactMode,
    bool IsVisible);

public static class TaskbarSlotCalculator
{
    public static TaskbarPlacementResult ComputePlacement(
        TaskbarLayoutSnapshot snapshot,
        TaskbarSettings settings,
        int expandedWidthPx,
        int compactWidthPx)
    {
        PixelRect bar = snapshot.TaskbarScreenRect;
        if (bar.IsEmpty || bar.Height < 20 || bar.Width < 120)
        {
            return new TaskbarPlacementResult(0, 0, 0, 0, 0, 0, true, false);
        }

        double scale = Math.Clamp(snapshot.DpiScale, 1.0, 4.0);
        int marginX = (int)Math.Round(8 * scale);
        int verticalPad = (int)Math.Round(4 * scale);
        int widgetHeight = Math.Max(24, bar.Height - (verticalPad * 2));
        int screenY = bar.Top + ((bar.Height - widgetHeight) / 2);

        var (safeLeft, safeRight) = ComputeSafeHorizontalSlot(snapshot, settings.Anchor, marginX);
        int availableWidth = Math.Max(0, safeRight - safeLeft);

        bool useCompact = settings.Compact switch
        {
            CompactMode.AlwaysCompact => true,
            CompactMode.AlwaysExpanded => false,
            _ => availableWidth < expandedWidthPx
        };

        int desiredWidth = useCompact ? compactWidthPx : expandedWidthPx;
        int finalWidth = Math.Clamp(desiredWidth, Math.Min(compactWidthPx, availableWidth), Math.Max(compactWidthPx, availableWidth));
        if (availableWidth < Math.Max(40, compactWidthPx / 2))
        {
            // Fallback clamp within bar bounds if UIA reports tight space
            finalWidth = Math.Min(compactWidthPx, Math.Max(48, bar.Width / 4));
        }

        int screenX = settings.Anchor switch
        {
            DockAnchor.TaskbarLeft => safeLeft,
            DockAnchor.CustomOffset => Math.Clamp(bar.Left + settings.CustomOffsetX, bar.Left + marginX, bar.Right - finalWidth - marginX),
            _ => Math.Max(safeLeft, safeRight - finalWidth)
        };

        screenX = Math.Clamp(screenX, bar.Left + marginX, Math.Max(bar.Left + marginX, bar.Right - finalWidth - marginX));

        return new TaskbarPlacementResult(
            ScreenX: screenX,
            ScreenY: screenY,
            RelativeX: screenX - bar.Left,
            RelativeY: screenY - bar.Top,
            Width: finalWidth,
            Height: widgetHeight,
            UseCompactMode: useCompact,
            IsVisible: true);
    }

    private static (int SafeLeft, int SafeRight) ComputeSafeHorizontalSlot(
        TaskbarLayoutSnapshot snapshot,
        DockAnchor anchor,
        int marginX)
    {
        PixelRect bar = snapshot.TaskbarScreenRect;
        int rightBoundary = bar.Right - marginX;
        int leftBoundary = bar.Left + marginX;

        if (snapshot.TrayAreaRect is { IsEmpty: false } tray)
        {
            rightBoundary = Math.Min(rightBoundary, tray.Left - marginX);
        }

        if (snapshot.RightWidgetsBounds is { IsEmpty: false } rightWidgets && rightWidgets.Left > bar.Left + (bar.Width / 2))
        {
            rightBoundary = Math.Min(rightBoundary, rightWidgets.Left - marginX);
        }

        if (snapshot.LeftReservedBounds is { IsEmpty: false } leftReserved && leftReserved.Right < bar.Left + (bar.Width / 2))
        {
            leftBoundary = Math.Max(leftBoundary, leftReserved.Right + marginX);
        }

        if (snapshot.AppButtonsBounds is { IsEmpty: false } apps)
        {
            if (anchor == DockAnchor.TaskbarLeft)
            {
                // Far-left slot: if centered taskbar, sit at left edge before centered apps;
                // if left-aligned taskbar with StartButton at left, still respect leftBoundary unless apps overlap completely.
                int candidateRight = apps.Left - marginX;
                if (snapshot.IsCenteredTaskbar && candidateRight - leftBoundary >= 64)
                {
                    return (leftBoundary, candidateRight);
                }

                // In left-aligned mode, allow far-left only if there's room before apps, else place after apps
                if (candidateRight - leftBoundary >= 64)
                {
                    return (leftBoundary, candidateRight);
                }
            }

            // Default (TrayLeft): sit between the right edge of app icons and left edge of tray
            int candidateLeft = Math.Max(leftBoundary, apps.Right + marginX);
            if (rightBoundary - candidateLeft >= 48)
            {
                return (candidateLeft, rightBoundary);
            }
        }

        return (leftBoundary, Math.Max(leftBoundary, rightBoundary));
    }
}

public static class FullscreenWindowClassifier
{
    public static bool IsNonOccludingShellClass(ReadOnlySpan<char> className) =>
        className.Equals("Progman", StringComparison.Ordinal) ||
        className.Equals("WorkerW", StringComparison.Ordinal) ||
        className.Equals("SHELLDLL_DefView", StringComparison.Ordinal) ||
        className.Equals("Shell_TrayWnd", StringComparison.Ordinal) ||
        className.Equals("Shell_SecondaryTrayWnd", StringComparison.Ordinal);

    public static bool DoesRectCoverMonitor(PixelRect windowRect, PixelRect monitorRect) =>
        !windowRect.IsEmpty &&
        !monitorRect.IsEmpty &&
        windowRect.Left <= monitorRect.Left &&
        windowRect.Top <= monitorRect.Top &&
        windowRect.Right >= monitorRect.Right &&
        windowRect.Bottom >= monitorRect.Bottom;
}
