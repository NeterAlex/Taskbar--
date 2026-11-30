using TaskbarCountdown.Core.Models;
using Windows.Win32.Graphics.Direct2D.Common;

namespace TaskbarCountdown.Rendering;

internal readonly record struct ThemeColors(
    bool IsDark,
    D2D1_COLOR_F WidgetRestBg,
    D2D1_COLOR_F WidgetHoverBg,
    D2D1_COLOR_F WidgetPressedBg,
    D2D1_COLOR_F WidgetHoverBorder,
    D2D1_COLOR_F PrimaryText,
    D2D1_COLOR_F SecondaryText,
    D2D1_COLOR_F MutedText,
    D2D1_COLOR_F FlyoutSurfaceBg,
    D2D1_COLOR_F FlyoutChromeBg,
    D2D1_COLOR_F FlyoutBorder,
    D2D1_COLOR_F FlyoutRowHoverBg,
    D2D1_COLOR_F FlyoutRowSelectedBg,
    D2D1_COLOR_F ControlSurfaceBg,
    D2D1_COLOR_F ControlHoverBg,
    D2D1_COLOR_F Divider,
    D2D1_COLOR_F Accent,
    D2D1_COLOR_F AccentSoftBg,
    D2D1_COLOR_F NeutralBadgeBg,
    D2D1_COLOR_F NeutralBadgeFg,
    D2D1_COLOR_F Warning,
    D2D1_COLOR_F WarningSoftBg,
    D2D1_COLOR_F Today,
    D2D1_COLOR_F TodaySoftBg,
    D2D1_COLOR_F Overdue,
    D2D1_COLOR_F OverdueSoftBg,
    D2D1_COLOR_F BadgeTextOnAccent);

/// <summary>
/// Precision Flat Utility palette modeled after dbx desktop style:
/// crisp white/slate surfaces, 1px hairline borders, monochrome hierarchy, and low-saturation semantic pills.
/// </summary>
internal static class FluentThemePalette
{
    public static ThemeColors Create(bool isDark, uint systemAccentArgb)
    {
        if (isDark)
        {
            return new ThemeColors(
                IsDark: true,
                WidgetRestBg: Rgba(255, 255, 255, 0.02f),
                WidgetHoverBg: Rgba(255, 255, 255, 0.075f),
                WidgetPressedBg: Rgba(255, 255, 255, 0.045f),
                WidgetHoverBorder: Rgba(255, 255, 255, 0.10f),
                PrimaryText: Rgb(235, 237, 240),
                SecondaryText: Rgb(142, 149, 162),
                MutedText: Rgb(95, 102, 115),
                FlyoutSurfaceBg: Rgb(24, 26, 31),
                FlyoutChromeBg: Rgb(31, 34, 41),
                FlyoutBorder: Rgb(46, 50, 59),
                FlyoutRowHoverBg: Rgb(37, 41, 50),
                FlyoutRowSelectedBg: Rgba(59, 130, 246, 0.11f),
                ControlSurfaceBg: Rgb(35, 38, 46),
                ControlHoverBg: Rgb(44, 48, 58),
                Divider: Rgb(42, 46, 55),
                Accent: Rgb(59, 130, 246),
                AccentSoftBg: Rgba(59, 130, 246, 0.16f),
                NeutralBadgeBg: Rgb(38, 42, 51),
                NeutralBadgeFg: Rgb(208, 213, 221),
                Warning: Rgb(245, 158, 11),
                WarningSoftBg: Rgba(245, 158, 11, 0.15f),
                Today: Rgb(74, 222, 128),
                TodaySoftBg: Rgba(34, 197, 94, 0.15f),
                Overdue: Rgb(248, 113, 113),
                OverdueSoftBg: Rgba(239, 68, 68, 0.15f),
                BadgeTextOnAccent: Rgb(255, 255, 255));
        }

        _ = systemAccentArgb;
        return new ThemeColors(
            IsDark: false,
            WidgetRestBg: Rgba(0, 0, 0, 0.02f),
            WidgetHoverBg: Rgba(0, 0, 0, 0.055f),
            WidgetPressedBg: Rgba(0, 0, 0, 0.085f),
            WidgetHoverBorder: Rgba(0, 0, 0, 0.09f),
            PrimaryText: Rgb(24, 26, 31),
            SecondaryText: Rgb(102, 112, 133),
            MutedText: Rgb(152, 162, 179),
            FlyoutSurfaceBg: Rgb(255, 255, 255),
            FlyoutChromeBg: Rgb(247, 248, 250),
            FlyoutBorder: Rgb(228, 231, 236),
            FlyoutRowHoverBg: Rgb(243, 245, 248),
            FlyoutRowSelectedBg: Rgb(239, 244, 255),
            ControlSurfaceBg: Rgb(255, 255, 255),
            ControlHoverBg: Rgb(242, 244, 247),
            Divider: Rgb(234, 236, 240),
            Accent: Rgb(37, 99, 235),
            AccentSoftBg: Rgb(238, 244, 255),
            NeutralBadgeBg: Rgb(242, 244, 247),
            NeutralBadgeFg: Rgb(52, 64, 84),
            Warning: Rgb(180, 83, 9),
            WarningSoftBg: Rgb(254, 243, 199),
            Today: Rgb(30, 126, 69),
            TodaySoftBg: Rgb(232, 245, 236),
            Overdue: Rgb(180, 35, 24),
            OverdueSoftBg: Rgb(254, 228, 226),
            BadgeTextOnAccent: Rgb(255, 255, 255));
    }

    public static D2D1_COLOR_F ResolveEventDotColor(AccentPreset preset, ThemeColors palette) => preset switch
    {
        AccentPreset.SkyBlue => palette.IsDark ? Rgb(96, 165, 250) : Rgb(37, 99, 235),
        AccentPreset.Amber => palette.Warning,
        AccentPreset.Emerald => palette.Today,
        AccentPreset.Coral => palette.IsDark ? Rgb(251, 113, 133) : Rgb(225, 29, 72),
        AccentPreset.Violet => palette.IsDark ? Rgb(167, 139, 250) : Rgb(124, 58, 237),
        _ => palette.SecondaryText
    };

    public static D2D1_COLOR_F Rgb(byte r, byte g, byte b) =>
        new() { r = r / 255f, g = g / 255f, b = b / 255f, a = 1.0f };

    public static D2D1_COLOR_F Rgba(byte r, byte g, byte b, float a) =>
        new() { r = r / 255f, g = g / 255f, b = b / 255f, a = a };

    public static D2D1_COLOR_F WithAlpha(D2D1_COLOR_F color, float a) =>
        new() { r = color.r, g = color.g, b = color.b, a = a };
}
