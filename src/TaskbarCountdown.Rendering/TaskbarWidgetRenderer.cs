using TaskbarCountdown.Core.Models;
using Windows.Win32.Graphics.Direct2D;
using Windows.Win32.Graphics.Direct2D.Common;
using Windows.Win32.Graphics.DirectWrite;

namespace TaskbarCountdown.Rendering;

internal readonly record struct WidgetRenderInput(
    CountdownEvaluation? ActiveEvaluation,
    int ActiveIndex,
    int TotalPinnedCount,
    bool IsHovered,
    bool IsPressed,
    bool IsCompact,
    float DpiScale,
    float FontScale,
    ThemeColors Palette);

/// <summary>
/// Renders the taskbar countdown surface in a restrained dbx-style flat utility aesthetic:
/// monochrome 1.25px geometric line icon, crisp typography, and subtle pastel status pills only when urgent.
/// </summary>
internal sealed unsafe class TaskbarWidgetRenderer(D2DRenderContext context)
{
    public (int ExpandedWidthPx, int CompactWidthPx) MeasurePreferredWidths(
        CountdownEvaluation? evaluation,
        float dpiScale,
        float fontScale)
    {
        float scale = Math.Clamp(dpiScale * fontScale, 0.85f, 4.0f);
        var (_, title, numText, unitText, _, _, urgency) = ExtractDisplayParts(evaluation);

        IDWriteTextFormat* titleFmt = context.GetOrCreateTextFormat(12.5f * scale, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_MEDIUM);
        IDWriteTextFormat* numFmt = context.GetOrCreateTextFormat(12.5f * scale, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD);
        IDWriteTextFormat* unitFmt = context.GetOrCreateTextFormat(11.5f * scale, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_NORMAL);

        float iconW = 14f * scale;
        float titleW = Math.Clamp(context.MeasureTextWidth(title, titleFmt), 24f * scale, 136f * scale);
        float valueW = context.MeasureTextWidth(numText, numFmt) +
                       (string.IsNullOrEmpty(unitText) ? 0f : context.MeasureTextWidth(unitText, unitFmt) + 2f * scale);
        float badgePad = urgency == UrgencyLevel.Normal ? 4f * scale : 12f * scale;

        int expanded = (int)Math.Ceiling((8f * scale) + iconW + (6f * scale) + titleW + (8f * scale) + valueW + badgePad + (8f * scale));
        int compact = (int)Math.Ceiling((8f * scale) + iconW + (5f * scale) + valueW + badgePad + (8f * scale));
        return (Math.Max(expanded, 108), Math.Max(compact, 60));
    }

    public void Render(
        nint widgetHwnd,
        int screenX,
        int screenY,
        int width,
        int height,
        WidgetRenderInput input)
    {
        context.RenderToLayeredWindow(widgetHwnd, screenX, screenY, width, height, targetWrapper =>
        {
            ID2D1RenderTarget* rt = (ID2D1RenderTarget*)targetWrapper.Ptr;
            float scale = Math.Clamp(input.DpiScale * input.FontScale, 0.85f, 4.0f);
            ThemeColors palette = input.Palette;
            var (iconKind, title, numText, unitText, statusFg, statusBg, urgency) = ExtractDisplayParts(input.ActiveEvaluation, palette);

            // 1. Subtle ghost highlight on hover/press (completely transparent at rest)
            D2D1_COLOR_F bg = input.IsPressed
                ? palette.WidgetPressedBg
                : input.IsHovered
                    ? palette.WidgetHoverBg
                    : palette.WidgetRestBg;

            var pillRect = new D2D_RECT_F { left = 0.5f, top = 1.5f, right = width - 0.5f, bottom = height - 1.5f };
            float pillRadius = 4.5f * input.DpiScale;
            D2DRenderContext.FillRoundedRect(rt, pillRect, pillRadius, bg);

            if (input.IsHovered)
            {
                D2DRenderContext.DrawRoundedRect(rt, pillRect, pillRadius, palette.WidgetHoverBorder, 1f);
            }

            // 2. Crisp 13.5px monochrome geometric line icon on left
            float padX = 8f * input.DpiScale;
            float iconSize = 13.5f * scale;
            float iconTop = (height - iconSize) / 2f;
            D2D1_COLOR_F iconColor = urgency is UrgencyLevel.Today or UrgencyLevel.Warning or UrgencyLevel.Overdue
                ? statusFg
                : palette.SecondaryText;
            VectorIcons.Draw(context, rt, iconKind, padX, iconTop, iconSize, iconColor, input.DpiScale);

            float cursorX = padX + iconSize + (6f * input.DpiScale);

            // 3. Measure right-side countdown value ("79" + "天" or pastel status chip)
            IDWriteTextFormat* numFmt = context.GetOrCreateTextFormat(12.5f * scale, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD);
            IDWriteTextFormat* unitFmt = context.GetOrCreateTextFormat(11.5f * scale, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_NORMAL);
            float numW = context.MeasureTextWidth(numText, numFmt);
            float unitW = string.IsNullOrEmpty(unitText) ? 0f : context.MeasureTextWidth(unitText, unitFmt) + (1.5f * input.DpiScale);
            float combinedTextW = numW + unitW;

            bool showPastelPill = urgency is UrgencyLevel.Today or UrgencyLevel.Warning or UrgencyLevel.Overdue;
            float chipPadX = showPastelPill ? 6f * input.DpiScale : 1f * input.DpiScale;
            float rightBlockW = combinedTextW + (chipPadX * 2f);
            float rightEdge = width - padX;
            float blockLeft = Math.Max(cursorX + (4f * input.DpiScale), rightEdge - rightBlockW);

            if (showPastelPill)
            {
                float chipH = Math.Min(height - (10f * input.DpiScale), 22f * scale);
                float chipTop = (height - chipH) / 2f;
                var chipRect = new D2D_RECT_F
                {
                    left = blockLeft,
                    top = chipTop,
                    right = rightEdge,
                    bottom = chipTop + chipH
                };
                D2DRenderContext.FillRoundedRect(rt, chipRect, 4f * input.DpiScale, statusBg);
            }

            float textStart = blockLeft + chipPadX;
            D2D1_COLOR_F numColor = showPastelPill ? statusFg : palette.PrimaryText;
            D2D1_COLOR_F unitColor = showPastelPill ? statusFg : palette.SecondaryText;

            context.DrawText(
                rt,
                numText,
                numFmt,
                new D2D_RECT_F { left = textStart, top = 0f, right = textStart + numW + 2f, bottom = height },
                numColor);

            if (!string.IsNullOrEmpty(unitText))
            {
                float unitLeft = textStart + numW + (1.5f * input.DpiScale);
                context.DrawText(
                    rt,
                    unitText,
                    unitFmt,
                    new D2D_RECT_F { left = unitLeft, top = 0.5f * input.DpiScale, right = rightEdge, bottom = height },
                    unitColor);
            }

            // 4. Event Title (expanded mode)
            float titleMaxRight = blockLeft - (6f * input.DpiScale);
            if (!input.IsCompact && titleMaxRight - cursorX >= 20f * input.DpiScale)
            {
                IDWriteTextFormat* titleFmt = context.GetOrCreateTextFormat(12.5f * scale, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_MEDIUM);
                context.DrawText(
                    rt,
                    title,
                    titleFmt,
                    new D2D_RECT_F { left = cursorX, top = 0f, right = titleMaxRight, bottom = height },
                    palette.PrimaryText);
            }

            // 5. Minimal micro-ticks at bottom only when hovered & multiple pinned events rotate
            if (input.TotalPinnedCount > 1 && input.IsHovered)
            {
                int count = Math.Min(input.TotalPinnedCount, 5);
                float tickW = 7f * input.DpiScale;
                float gap = 3f * input.DpiScale;
                float totalW = (count * tickW) + ((count - 1) * gap);
                float startX = (width - totalW) / 2f;
                float tickY = height - (3.5f * input.DpiScale);
                for (int i = 0; i < count; i++)
                {
                    D2D1_COLOR_F c = i == input.ActiveIndex
                        ? palette.Accent
                        : FluentThemePalette.WithAlpha(palette.SecondaryText, 0.35f);
                    D2DRenderContext.FillRoundedRect(
                        rt,
                        new D2D_RECT_F { left = startX + i * (tickW + gap), top = tickY, right = startX + i * (tickW + gap) + tickW, bottom = tickY + 1.5f * input.DpiScale },
                        0.75f,
                        c);
                }
            }
        });
    }

    internal static (VectorIconKind Icon, string Title, string NumberText, string UnitText, D2D1_COLOR_F StatusFg, D2D1_COLOR_F StatusBg, UrgencyLevel Urgency) ExtractDisplayParts(
        CountdownEvaluation? evaluation,
        ThemeColors? palette = null)
    {
        ThemeColors pal = palette ?? FluentThemePalette.Create(false, 0);
        if (evaluation is null)
        {
            return (VectorIconKind.Calendar, "添加倒数日", "+ 新建", "", pal.Accent, pal.AccentSoftBg, UrgencyLevel.Normal);
        }

        return evaluation.Value switch
        {
            UpcomingCountdown u => (
                ResolveIconForItem(u.Event),
                u.Event.Title,
                u.RemainingValue == 0 ? "今天" : u.RemainingValue.ToString(System.Globalization.CultureInfo.InvariantCulture),
                u.RemainingValue == 0 ? "" : u.UnitLabel,
                u.Urgency == UrgencyLevel.Warning ? pal.Warning : pal.NeutralBadgeFg,
                u.Urgency == UrgencyLevel.Warning ? pal.WarningSoftBg : pal.NeutralBadgeBg,
                u.Urgency),

            TodayCountdown t => (
                ResolveIconForItem(t.Event),
                t.Event.Title,
                FormatTodayNumber(t),
                "",
                pal.Today,
                pal.TodaySoftBg,
                UrgencyLevel.Today),

            OverdueCountdown o => (
                ResolveIconForItem(o.Event),
                o.Event.Title,
                $"+{o.ElapsedDays}",
                o.UnitLabel,
                pal.Overdue,
                pal.OverdueSoftBg,
                UrgencyLevel.Overdue),

            _ => (VectorIconKind.Calendar, "倒数日", "0", "天", pal.SecondaryText, pal.NeutralBadgeBg, UrgencyLevel.Normal)
        };
    }

    private static string FormatTodayNumber(TodayCountdown t)
    {
        if (t.Event.DisplayMode == CountdownDisplayMode.ExactHoursMinutes)
        {
            if (t.RemainingTimeSpan <= TimeSpan.Zero)
            {
                return "已到点";
            }

            if (t.RemainingTimeSpan.TotalHours >= 1)
            {
                return $"{(int)t.RemainingTimeSpan.TotalHours}h{t.RemainingTimeSpan.Minutes:D2}m";
            }

            return $"{Math.Max(1, (int)Math.Ceiling(t.RemainingTimeSpan.TotalMinutes))}m";
        }

        return "今天";
    }

    private static VectorIconKind ResolveIconForItem(CountdownItem item)
    {
        if (item.Rule is LunarAnnualRule && item.IconGlyph is "calendar" or "📅")
        {
            return VectorIconKind.LunarMoon;
        }

        if (item.DisplayMode == CountdownDisplayMode.WorkdaysOnly && item.IconGlyph is "calendar" or "📅")
        {
            return VectorIconKind.Briefcase;
        }

        return VectorIcons.ResolveEventIcon(item.IconGlyph);
    }
}
