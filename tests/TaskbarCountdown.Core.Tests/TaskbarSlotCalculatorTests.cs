using TaskbarCountdown.Core.Layout;
using TaskbarCountdown.Core.Models;
using Xunit;

namespace TaskbarCountdown.Core.Tests;

public sealed class TaskbarSlotCalculatorTests
{
    [Fact]
    public void ComputePlacementCenteredTaskbarTrayLeftPlacesAdjacentToTray()
    {
        var snapshot = new TaskbarLayoutSnapshot
        {
            TaskbarScreenRect = new PixelRect(0, 1032, 1920, 1080),
            MonitorScreenRect = new PixelRect(0, 0, 1920, 1080),
            DpiScale = 1.0,
            IsCenteredTaskbar = true,
            IsAutoHide = false,
            IsWin11XamlTaskbar = true,
            AppButtonsBounds = new PixelRect(700, 1032, 1220, 1080),
            TrayAreaRect = new PixelRect(1680, 1032, 1920, 1080)
        };

        var result = TaskbarSlotCalculator.ComputePlacement(
            snapshot,
            new TaskbarSettings { Anchor = DockAnchor.TrayLeft },
            expandedWidthPx: 180,
            compactWidthPx: 76);

        Assert.True(result.IsVisible);
        Assert.False(result.UseCompactMode);
        Assert.Equal(180, result.Width);
        Assert.Equal(40, result.Height); // 48 - 2*4
        Assert.Equal(1680 - 8 - 180, result.ScreenX);
        Assert.Equal(result.ScreenX, result.RelativeX);
        Assert.Equal(4, result.RelativeY);
    }

    [Fact]
    public void ComputePlacementCrowdedTaskbarSwitchesToCompactAutomatically()
    {
        var snapshot = new TaskbarLayoutSnapshot
        {
            TaskbarScreenRect = new PixelRect(0, 1032, 1920, 1080),
            MonitorScreenRect = new PixelRect(0, 0, 1920, 1080),
            DpiScale = 1.0,
            IsCenteredTaskbar = false,
            IsAutoHide = false,
            IsWin11XamlTaskbar = true,
            AppButtonsBounds = new PixelRect(48, 1032, 1550, 1080),
            TrayAreaRect = new PixelRect(1680, 1032, 1920, 1080) // gap = 1680 - 1550 - 16 = 114px < 180px
        };

        var result = TaskbarSlotCalculator.ComputePlacement(
            snapshot,
            new TaskbarSettings { Anchor = DockAnchor.TrayLeft, Compact = CompactMode.Auto },
            expandedWidthPx: 180,
            compactWidthPx: 76);

        Assert.True(result.IsVisible);
        Assert.True(result.UseCompactMode);
        Assert.Equal(76, result.Width);
        Assert.True(result.ScreenX >= 1550);
        Assert.True(result.ScreenX + result.Width <= 1680);
    }

    [Fact]
    public void ComputePlacementSecondaryNegativeMonitorComputesRelativeCoordinatesCorrectly()
    {
        var snapshot = new TaskbarLayoutSnapshot
        {
            TaskbarScreenRect = new PixelRect(-1920, 1008, 0, 1080),
            MonitorScreenRect = new PixelRect(-1920, 0, 0, 1080),
            DpiScale = 1.5,
            IsCenteredTaskbar = true,
            IsAutoHide = false,
            IsWin11XamlTaskbar = true,
            AppButtonsBounds = new PixelRect(-1200, 1008, -720, 1080),
            TrayAreaRect = new PixelRect(-160, 1008, 0, 1080)
        };

        var result = TaskbarSlotCalculator.ComputePlacement(
            snapshot,
            new TaskbarSettings { Anchor = DockAnchor.TaskbarLeft },
            expandedWidthPx: 240,
            compactWidthPx: 100);

        Assert.True(result.IsVisible);
        Assert.False(result.UseCompactMode);
        Assert.True(result.ScreenX < 0);
        Assert.Equal(12, result.RelativeX); // 8 * 1.5
        Assert.Equal(result.ScreenX - (-1920), result.RelativeX);
    }

    [Fact]
    public void ComputePlacementHiddenOrCollapsedTaskbarReturnsInvisible()
    {
        var snapshot = new TaskbarLayoutSnapshot
        {
            TaskbarScreenRect = new PixelRect(0, 1080, 1920, 1080),
            MonitorScreenRect = new PixelRect(0, 0, 1920, 1080),
            DpiScale = 1.0,
            IsCenteredTaskbar = true,
            IsAutoHide = true,
            IsWin11XamlTaskbar = true
        };

        var result = TaskbarSlotCalculator.ComputePlacement(
            snapshot,
            new TaskbarSettings(),
            expandedWidthPx: 180,
            compactWidthPx: 76);

        Assert.False(result.IsVisible);
    }
}
