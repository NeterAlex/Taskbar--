using TaskbarCountdown.Core.Calendar;
using TaskbarCountdown.Core.Models;
using Windows.Win32.Graphics.Direct2D;
using Windows.Win32.Graphics.Direct2D.Common;
using Windows.Win32.Graphics.DirectWrite;

namespace TaskbarCountdown.Rendering;

/// <summary>
/// Renders a compact read-only dbx-styled hover preview card above the taskbar widget.
/// </summary>
internal sealed unsafe class HoverTooltipRenderer(D2DRenderContext context)
{
    public const int WidthDip = 236;
    private const float ShadowPadDip = 4f;

    public static (int WidthPx, int HeightPx) MeasureSize(IReadOnlyList<CountdownEvaluation> evaluations, float dpiScale)
    {
        int extraRows = Math.Clamp(evaluations.Count - 1, 0, 2);
        float heightDip = evaluations.Count == 0
            ? 56f
            : 66f + (extraRows > 0 ? 10f + extraRows * 22f : 0f);

        return (
            (int)Math.Ceiling((WidthDip + (ShadowPadDip * 2f)) * dpiScale),
            (int)Math.Ceiling((heightDip + (ShadowPadDip * 2f)) * dpiScale));
    }

    public (int WidthPx, int HeightPx) MeasureTextTip(string text, float dpiScale)
    {
        float s = Math.Clamp(dpiScale, 1f, 4f);
        IDWriteTextFormat* fmt = context.GetOrCreateTextFormat(12f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_NORMAL, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);
        float textW = context.MeasureTextWidth(text, fmt);
        float cardW = Math.Max(40f * s, textW + (18f * s));
        float cardH = 26f * s;
        return (
            (int)Math.Ceiling(cardW + (ShadowPadDip * 2f * s)),
            (int)Math.Ceiling(cardH + (ShadowPadDip * 2f * s)));
    }

    public void RenderTextTip(
        nint hwndPtr,
        int screenX,
        int screenY,
        int widthPx,
        int heightPx,
        float dpiScale,
        string text,
        ThemeColors palette)
    {
        context.RenderToLayeredWindow(hwndPtr, screenX, screenY, widthPx, heightPx, targetWrapper =>
        {
            ID2D1RenderTarget* rt = (ID2D1RenderTarget*)targetWrapper.Ptr;
            float s = Math.Clamp(dpiScale, 1f, 4f);
            float padX = ShadowPadDip * s;
            float padTop = 3f * s;
            float padBottom = 5f * s;
            var card = new D2D_RECT_F { left = padX, top = padTop, right = widthPx - padX, bottom = heightPx - padBottom };
            D2DRenderContext.DrawDropShadow(rt, card, 4f * s, s, palette.TooltipShadow);
            D2DRenderContext.FillRoundedRect(rt, card, 4f * s, palette.FlyoutSurfaceBg);
            D2DRenderContext.DrawRoundedRect(rt, card, 4f * s, palette.FlyoutBorder, 1f);

            IDWriteTextFormat* fmt = context.GetOrCreateTextFormat(12f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_NORMAL, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);
            context.DrawText(rt, text, fmt, new D2D_RECT_F { left = card.left + (4f * s), top = card.top, right = card.right - (4f * s), bottom = card.bottom }, palette.PrimaryText);
        });
    }

    public void Render(
        nint hwndPtr,
        int screenX,
        int screenY,
        int widthPx,
        int heightPx,
        float dpiScale,
        CountdownEvaluation? active,
        IReadOnlyList<CountdownEvaluation> allEvaluations,
        ThemeColors palette)
    {
        context.RenderToLayeredWindow(hwndPtr, screenX, screenY, widthPx, heightPx, targetWrapper =>
        {
            ID2D1RenderTarget* rt = (ID2D1RenderTarget*)targetWrapper.Ptr;
            float s = Math.Clamp(dpiScale, 1f, 4f);
            float cardLeft = ShadowPadDip * s;
            float cardTop = 3f * s;
            float cardRight = widthPx - (ShadowPadDip * s);
            float cardBottom = heightPx - (5f * s);
            float pad = 11f * s;

            var card = new D2D_RECT_F { left = cardLeft, top = cardTop, right = cardRight, bottom = cardBottom };
            D2DRenderContext.DrawDropShadow(rt, card, 8f * s, s, palette.TooltipShadow);
            D2DRenderContext.FillRoundedRect(rt, card, 8f * s, palette.FlyoutSurfaceBg);
            D2DRenderContext.DrawRoundedRect(rt, card, 8f * s, palette.FlyoutBorder, 1f);

            IDWriteTextFormat* titleFmt = context.GetOrCreateTextFormat(12.5f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD);
            IDWriteTextFormat* subFmt = context.GetOrCreateTextFormat(12f * s);
            IDWriteTextFormat* badgeFmt = context.GetOrCreateTextFormat(11.5f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);

            if (active is null)
            {
                context.DrawText(rt, "暂无日程", titleFmt, new D2D_RECT_F { left = cardLeft + pad, top = cardTop + 10f * s, right = cardRight - pad, bottom = cardTop + 30f * s }, palette.PrimaryText);
                context.DrawText(rt, "点击或按 Ctrl+Alt+D 添加", subFmt, new D2D_RECT_F { left = cardLeft + pad, top = cardTop + 30f * s, right = cardRight - pad, bottom = cardTop + 46f * s }, palette.SecondaryText);
                return;
            }

            var (iconKind, title, numText, unitText, statusFg, statusBg, urgency) = TaskbarWidgetRenderer.ExtractDisplayParts(active, palette);
            string subDate = FormatTooltipSubtitle(active);

            VectorIcons.Draw(context, rt, iconKind, cardLeft + pad, cardTop + 12f * s, 13.5f * s, urgency == UrgencyLevel.Normal ? palette.SecondaryText : statusFg, s);

            string badgeFull = string.IsNullOrEmpty(unitText) ? numText : $"{numText} {unitText}";
            float badgeW = context.MeasureTextWidth(badgeFull, badgeFmt, tabularFigures: true) + (urgency == UrgencyLevel.Normal ? 4f * s : 12f * s);
            var badgeRect = new D2D_RECT_F { left = cardRight - pad - badgeW, top = cardTop + 10f * s, right = cardRight - pad, bottom = cardTop + 30f * s };
            if (urgency != UrgencyLevel.Normal)
            {
                D2DRenderContext.FillRoundedRect(rt, badgeRect, 4f * s, statusBg);
            }

            D2D1_COLOR_F badgeFg = urgency == UrgencyLevel.Normal && active.Value is not OverdueCountdown
                ? palette.PrimaryText
                : statusFg;
            context.DrawText(rt, badgeFull, badgeFmt, badgeRect, badgeFg, tabularFigures: true);

            context.DrawText(rt, title, titleFmt, new D2D_RECT_F { left = cardLeft + pad + 18f * s, top = cardTop + 9f * s, right = badgeRect.left - 6f * s, bottom = cardTop + 29f * s }, palette.PrimaryText);
            context.DrawText(rt, subDate, subFmt, new D2D_RECT_F { left = cardLeft + pad, top = cardTop + 34f * s, right = cardRight - pad, bottom = cardTop + 52f * s }, palette.SecondaryText);

            // Up to 2 additional upcoming items below hairline divider
            List<CountdownEvaluation> extras = [];
            Guid? activeId = GetId(active);
            for (int i = 0; i < allEvaluations.Count && extras.Count < 2; i++)
            {
                if (GetId(allEvaluations[i]) != activeId)
                {
                    extras.Add(allEvaluations[i]);
                }
            }

            if (extras.Count > 0)
            {
                float lineY = cardTop + 58f * s;
                D2DRenderContext.DrawLine(rt, cardLeft + pad, lineY, cardRight - pad, lineY, palette.Divider, 1f);
                float rowY = lineY + 6f * s;
                foreach (CountdownEvaluation extra in extras)
                {
                    var (_, eTitle, eNum, eUnit, eFg, _, eUrgency) = TaskbarWidgetRenderer.ExtractDisplayParts(extra, palette);
                    string eBadge = string.IsNullOrEmpty(eUnit) ? eNum : $"{eNum} {eUnit}";
                    float eBadgeW = Math.Max(34f * s, context.MeasureTextWidth(eBadge, subFmt, tabularFigures: true) + 4f * s);
                    context.DrawText(rt, eTitle, subFmt, new D2D_RECT_F { left = cardLeft + pad, top = rowY, right = cardRight - pad - eBadgeW - 4f * s, bottom = rowY + 20f * s }, palette.SecondaryText);
                    IDWriteTextFormat* rightFmt = context.GetOrCreateTextFormat(12f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_MEDIUM, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_TRAILING);
                    D2D1_COLOR_F eTextFg = eUrgency == UrgencyLevel.Normal ? palette.SecondaryText : eFg;
                    context.DrawText(rt, eBadge, rightFmt, new D2D_RECT_F { left = cardRight - pad - eBadgeW, top = rowY, right = cardRight - pad, bottom = rowY + 20f * s }, eTextFg, tabularFigures: true);
                    rowY += 22f * s;
                }
            }
        });
    }

    private static string FormatTooltipSubtitle(CountdownEvaluation? eval) => eval?.Value switch
    {
        UpcomingCountdown u when u.RemainingTimeSpan.TotalHours <= 48 =>
            $"{u.SecondaryDateLabel} · 约 {Math.Max(1, (int)Math.Ceiling(u.RemainingTimeSpan.TotalHours))} 小时",
        UpcomingCountdown u when u.TargetDate.Year is >= ChineseLunarCalendar.MinYear and <= ChineseLunarCalendar.MaxYear =>
            $"{u.SecondaryDateLabel} · 农历{ChineseLunarCalendar.FromSolar(u.TargetDate).FormatChinese()}",
        UpcomingCountdown u => u.SecondaryDateLabel,
        TodayCountdown t => t.SecondaryDateLabel,
        OverdueCountdown o => o.SecondaryDateLabel,
        _ => ""
    };

    private static Guid? GetId(CountdownEvaluation? eval) => eval?.Value switch
    {
        UpcomingCountdown u => u.Event.Id,
        TodayCountdown t => t.Event.Id,
        OverdueCountdown o => o.Event.Id,
        ArchivedCountdown a => a.Event.Id,
        _ => null
    };
}
