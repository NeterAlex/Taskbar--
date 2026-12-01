using TaskbarCountdown.Core.Models;
using TaskbarCountdown.Interop.Win32;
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
    D2D1_COLOR_F WindowCanvasBg,
    D2D1_COLOR_F CardBg,
    D2D1_COLOR_F CardBorder,
    D2D1_COLOR_F FlyoutSurfaceBg,
    D2D1_COLOR_F FlyoutChromeBg,
    D2D1_COLOR_F FlyoutBorder,
    D2D1_COLOR_F FlyoutRowHoverBg,
    D2D1_COLOR_F FlyoutRowPressedBg,
    D2D1_COLOR_F FlyoutRowSelectedBg,
    D2D1_COLOR_F ControlSurfaceBg,
    D2D1_COLOR_F ControlHoverBg,
    D2D1_COLOR_F ControlPressedBg,
    D2D1_COLOR_F EditBoxSurfaceBg,
    D2D1_COLOR_F ControlBorder,
    D2D1_COLOR_F ControlElevationTopBorder,
    D2D1_COLOR_F ControlBottomBorder,
    D2D1_COLOR_F SwitchOffStroke,
    D2D1_COLOR_F SwitchOffThumb,
    D2D1_COLOR_F Divider,
    D2D1_COLOR_F Accent,
    D2D1_COLOR_F AccentHover,
    D2D1_COLOR_F AccentPressed,
    D2D1_COLOR_F AccentSoftBg,
    D2D1_COLOR_F NeutralBadgeBg,
    D2D1_COLOR_F NeutralBadgeFg,
    D2D1_COLOR_F Warning,
    D2D1_COLOR_F WarningSoftBg,
    D2D1_COLOR_F Today,
    D2D1_COLOR_F TodaySoftBg,
    D2D1_COLOR_F Overdue,
    D2D1_COLOR_F OverdueSoftBg,
    D2D1_COLOR_F BadgeTextOnAccent,
    D2D1_COLOR_F FocusOuterStroke,
    D2D1_COLOR_F FocusInnerStroke,
    D2D1_COLOR_F ScrollThumbBg,
    D2D1_COLOR_F ScrollThumbHoverBg,
    D2D1_COLOR_F TooltipShadow,
    bool IsHighContrast = false);

/// <summary>
/// WinUI 3 (Fluent Design System 2) Light/Dark/High-Contrast theme tokens with adaptive Windows system
/// accent colors, translucent elevation layers, control bevel borders, and Windows 11 hover surfaces.
/// </summary>
internal static class FluentThemePalette
{
    public static ThemeColors Create(
        bool isDark,
        uint systemAccentArgb,
        bool useBackdrop = false,
        bool isHighContrast = false,
        HighContrastColors? highContrast = null)
    {
        if (isHighContrast && highContrast is { } hc)
        {
            return CreateHighContrast(hc);
        }

        D2D1_COLOR_F accent = ResolveWinUi3Accent(systemAccentArgb, isDark);
        D2D1_COLOR_F accentHover = WithAlpha(accent, isDark ? 0.90f : 0.88f);
        D2D1_COLOR_F accentPressed = WithAlpha(accent, isDark ? 0.78f : 0.76f);
        float accentLum = (0.2126f * accent.r) + (0.7152f * accent.g) + (0.0722f * accent.b);
        D2D1_COLOR_F textOnAccent = accentLum > 0.46f ? Rgb(0, 0, 0) : Rgb(255, 255, 255);

        if (isDark)
        {
            return new ThemeColors(
                IsDark: true,
                WidgetRestBg: Rgba(255, 255, 255, 0.0f),
                WidgetHoverBg: Rgba(255, 255, 255, 0.082f),
                WidgetPressedBg: Rgba(255, 255, 255, 0.048f),
                WidgetHoverBorder: Rgba(255, 255, 255, 0.075f),
                PrimaryText: Rgb(255, 255, 255),
                SecondaryText: Rgba(255, 255, 255, 0.786f),
                MutedText: Rgba(255, 255, 255, 0.544f),
                WindowCanvasBg: useBackdrop ? Rgba(0, 0, 0, 0.0f) : Rgb(32, 32, 32),
                CardBg: useBackdrop ? Rgba(255, 255, 255, 0.058f) : Rgb(43, 43, 43),
                CardBorder: Rgba(255, 255, 255, 0.068f),
                FlyoutSurfaceBg: useBackdrop ? Rgba(44, 44, 44, 0.95f) : Rgb(44, 44, 44),
                FlyoutChromeBg: useBackdrop ? Rgba(255, 255, 255, 0.045f) : Rgb(38, 38, 38),
                FlyoutBorder: Rgba(255, 255, 255, 0.085f),
                FlyoutRowHoverBg: Rgba(255, 255, 255, 0.0605f),
                FlyoutRowPressedBg: Rgba(255, 255, 255, 0.0419f),
                FlyoutRowSelectedBg: Rgba(255, 255, 255, 0.052f),
                ControlSurfaceBg: useBackdrop ? Rgba(255, 255, 255, 0.0605f) : Rgb(50, 50, 50),
                ControlHoverBg: useBackdrop ? Rgba(255, 255, 255, 0.0837f) : Rgb(58, 58, 58),
                ControlPressedBg: useBackdrop ? Rgba(255, 255, 255, 0.0326f) : Rgb(44, 44, 44),
                EditBoxSurfaceBg: Rgb(50, 50, 50),
                ControlBorder: Rgba(255, 255, 255, 0.07f),
                ControlElevationTopBorder: Rgba(255, 255, 255, 0.095f),
                ControlBottomBorder: Rgba(255, 255, 255, 0.12f),
                SwitchOffStroke: Rgba(255, 255, 255, 0.544f),
                SwitchOffThumb: Rgba(255, 255, 255, 0.786f),
                Divider: Rgba(255, 255, 255, 0.0837f),
                Accent: accent,
                AccentHover: accentHover,
                AccentPressed: accentPressed,
                AccentSoftBg: WithAlpha(accent, 0.17f),
                NeutralBadgeBg: Rgb(50, 50, 52),
                NeutralBadgeFg: Rgba(255, 255, 255, 0.85f),
                Warning: Rgb(252, 225, 0),
                WarningSoftBg: Rgba(252, 225, 0, 0.13f),
                Today: Rgb(108, 203, 95),
                TodaySoftBg: Rgba(108, 203, 95, 0.14f),
                Overdue: Rgb(255, 153, 164),
                OverdueSoftBg: Rgba(255, 153, 164, 0.14f),
                BadgeTextOnAccent: textOnAccent,
                FocusOuterStroke: Rgb(255, 255, 255),
                FocusInnerStroke: Rgba(0, 0, 0, 0.70f),
                ScrollThumbBg: Rgba(255, 255, 255, 0.36f),
                ScrollThumbHoverBg: Rgba(255, 255, 255, 0.54f),
                TooltipShadow: Rgba(0, 0, 0, 0.32f));
        }

        return new ThemeColors(
            IsDark: false,
            WidgetRestBg: Rgba(0, 0, 0, 0.0f),
            WidgetHoverBg: Rgba(255, 255, 255, 0.58f),
            WidgetPressedBg: Rgba(255, 255, 255, 0.36f),
            WidgetHoverBorder: Rgba(0, 0, 0, 0.055f),
            PrimaryText: Rgba(0, 0, 0, 0.896f),
            SecondaryText: Rgba(0, 0, 0, 0.606f),
            MutedText: Rgba(0, 0, 0, 0.446f),
            WindowCanvasBg: useBackdrop ? Rgba(0, 0, 0, 0.0f) : Rgb(243, 243, 243),
            CardBg: useBackdrop ? Rgba(255, 255, 255, 0.70f) : Rgb(251, 251, 251),
            CardBorder: Rgba(0, 0, 0, 0.058f),
            FlyoutSurfaceBg: useBackdrop ? Rgba(252, 252, 252, 0.96f) : Rgb(252, 252, 252),
            FlyoutChromeBg: useBackdrop ? Rgba(0, 0, 0, 0.036f) : Rgb(245, 245, 245),
            FlyoutBorder: Rgba(0, 0, 0, 0.08f),
            FlyoutRowHoverBg: Rgba(0, 0, 0, 0.0373f),
            FlyoutRowPressedBg: Rgba(0, 0, 0, 0.0241f),
            FlyoutRowSelectedBg: Rgba(0, 0, 0, 0.028f),
            ControlSurfaceBg: useBackdrop ? Rgba(255, 255, 255, 0.70f) : Rgb(255, 255, 255),
            ControlHoverBg: useBackdrop ? Rgba(249, 249, 249, 0.50f) : Rgb(247, 247, 247),
            ControlPressedBg: useBackdrop ? Rgba(249, 249, 249, 0.30f) : Rgb(242, 242, 242),
            EditBoxSurfaceBg: Rgb(255, 255, 255),
            ControlBorder: Rgba(0, 0, 0, 0.058f),
            ControlElevationTopBorder: Rgba(0, 0, 0, 0.058f),
            ControlBottomBorder: Rgba(0, 0, 0, 0.162f),
            SwitchOffStroke: Rgba(0, 0, 0, 0.446f),
            SwitchOffThumb: Rgba(0, 0, 0, 0.606f),
            Divider: Rgba(0, 0, 0, 0.058f),
            Accent: accent,
            AccentHover: accentHover,
            AccentPressed: accentPressed,
            AccentSoftBg: WithAlpha(accent, 0.10f),
            NeutralBadgeBg: Rgb(238, 238, 240),
            NeutralBadgeFg: Rgba(0, 0, 0, 0.80f),
            Warning: Rgb(157, 93, 0),
            WarningSoftBg: Rgb(255, 244, 206),
            Today: Rgb(15, 123, 15),
            TodaySoftBg: Rgb(223, 246, 221),
            Overdue: Rgb(196, 43, 28),
            OverdueSoftBg: Rgb(253, 231, 233),
            BadgeTextOnAccent: textOnAccent,
            FocusOuterStroke: Rgba(0, 0, 0, 0.896f),
            FocusInnerStroke: Rgb(255, 255, 255),
            ScrollThumbBg: Rgba(0, 0, 0, 0.38f),
            ScrollThumbHoverBg: Rgba(0, 0, 0, 0.56f),
            TooltipShadow: Rgba(0, 0, 0, 0.14f));
    }

    private static ThemeColors CreateHighContrast(HighContrastColors hc)
    {
        D2D1_COLOR_F win = FromColorRef(hc.WindowRgb);
        D2D1_COLOR_F winText = FromColorRef(hc.WindowTextRgb);
        D2D1_COLOR_F highlight = FromColorRef(hc.HighlightRgb);
        D2D1_COLOR_F highlightText = FromColorRef(hc.HighlightTextRgb);
        D2D1_COLOR_F btnFace = FromColorRef(hc.ButtonFaceRgb);
        D2D1_COLOR_F btnText = FromColorRef(hc.ButtonTextRgb);
        D2D1_COLOR_F grayText = FromColorRef(hc.GrayTextRgb);
        bool isDark = ((0.2126f * win.r) + (0.7152f * win.g) + (0.0722f * win.b)) < 0.5f;

        return new ThemeColors(
            IsDark: isDark,
            WidgetRestBg: Rgba(0, 0, 0, 0.0f),
            WidgetHoverBg: btnFace,
            WidgetPressedBg: highlight,
            WidgetHoverBorder: btnText,
            PrimaryText: winText,
            SecondaryText: btnText,
            MutedText: grayText,
            WindowCanvasBg: win,
            CardBg: win,
            CardBorder: btnText,
            FlyoutSurfaceBg: win,
            FlyoutChromeBg: btnFace,
            FlyoutBorder: btnText,
            FlyoutRowHoverBg: btnFace,
            FlyoutRowPressedBg: btnFace,
            FlyoutRowSelectedBg: btnFace,
            ControlSurfaceBg: btnFace,
            ControlHoverBg: btnFace,
            ControlPressedBg: btnFace,
            EditBoxSurfaceBg: win,
            ControlBorder: btnText,
            ControlElevationTopBorder: btnText,
            ControlBottomBorder: btnText,
            SwitchOffStroke: btnText,
            SwitchOffThumb: btnText,
            Divider: btnText,
            Accent: highlight,
            AccentHover: highlight,
            AccentPressed: highlight,
            AccentSoftBg: btnFace,
            NeutralBadgeBg: btnFace,
            NeutralBadgeFg: btnText,
            Warning: highlight,
            WarningSoftBg: btnFace,
            Today: highlight,
            TodaySoftBg: btnFace,
            Overdue: highlight,
            OverdueSoftBg: btnFace,
            BadgeTextOnAccent: highlightText,
            FocusOuterStroke: winText,
            FocusInnerStroke: win,
            ScrollThumbBg: btnText,
            ScrollThumbHoverBg: highlight,
            TooltipShadow: Rgba(0, 0, 0, 0.0f),
            IsHighContrast: true);
    }

    private static D2D1_COLOR_F FromColorRef(uint colorRef)
    {
        byte r = (byte)(colorRef & 0xFFu);
        byte g = (byte)((colorRef >> 8) & 0xFFu);
        byte b = (byte)((colorRef >> 16) & 0xFFu);
        return Rgb(r, g, b);
    }

    private static D2D1_COLOR_F ResolveWinUi3Accent(uint argb, bool isDark)
    {
        if ((argb & 0x00FFFFFFu) == 0)
        {
            argb = 0xFF0078D4u;
        }

        float r = ((argb >> 16) & 0xFFu) / 255f;
        float g = ((argb >> 8) & 0xFFu) / 255f;
        float b = (argb & 0xFFu) / 255f;

        if (isDark)
        {
            // Approximate SystemAccentColorLight2 (brightened for dark surfaces + dark foreground text)
            r += (1f - r) * 0.36f;
            g += (1f - g) * 0.36f;
            b += (1f - b) * 0.36f;
        }
        else
        {
            // Approximate SystemAccentColorDark1 (rich contrast on light surfaces + white foreground text)
            float lum = (0.2126f * r) + (0.7152f * g) + (0.0722f * b);
            float factor = lum > 0.55f ? 0.72f : 0.88f;
            r *= factor;
            g *= factor;
            b *= factor;
        }

        return new D2D1_COLOR_F { r = r, g = g, b = b, a = 1.0f };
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

    public static D2D1_COLOR_F Lerp(D2D1_COLOR_F a, D2D1_COLOR_F b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new D2D1_COLOR_F
        {
            r = a.r + ((b.r - a.r) * t),
            g = a.g + ((b.g - a.g) * t),
            b = a.b + ((b.b - a.b) * t),
            a = a.a + ((b.a - a.a) * t)
        };
    }
}
