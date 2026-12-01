using TaskbarCountdown.Core.Calendar;
using TaskbarCountdown.Core.Models;
using Windows.Win32.Graphics.Direct2D;
using Windows.Win32.Graphics.Direct2D.Common;
using Windows.Win32.Graphics.DirectWrite;

namespace TaskbarCountdown.Rendering;

/// <summary>
/// WinUI 3 (Fluent Design System 2) Flyout renderer with SolidBackgroundFillColorBase canvas,
/// CardBackgroundFillColorDefault elevation groups, 3x16px ListView selection pill,
/// 2px TextBox accent focus underline, 40x20 ToggleSwitch, and circular CalendarView selection.
/// </summary>
internal sealed unsafe class FlyoutRenderer(D2DRenderContext context)
{
    public const int BaseWidthDip = 360;
    public const int MaxHeightDip = 620;

    private static readonly string[] RuleLabels = ["单次", "公历年", "农历年", "每月", "每周"];
    private static readonly string[] WeekdayLabels = ["日", "一", "二", "三", "四", "五", "六"];
    private static readonly string[] CalendarHeaderWeekdays = ["一", "二", "三", "四", "五", "六", "日"];
    private static readonly string[] DisplayModeLabels = ["自然日", "工作日", "小时"];
    private static readonly AccentPreset[] AccentOrder =
    [
        AccentPreset.System,
        AccentPreset.SkyBlue,
        AccentPreset.Emerald,
        AccentPreset.Amber,
        AccentPreset.Coral,
        AccentPreset.Violet
    ];

    public static int MeasureDesiredHeightPx(
        FlyoutPage page,
        int eventCount,
        float dpiScale,
        int ruleKindIndex = 0,
        bool isCalendarOpen = false,
        bool hasCustomOffset = false,
        bool advancedSettingsOpen = false)
    {
        float settingsHeight = 480f + (hasCustomOffset ? 32f : 0f) + (advancedSettingsOpen ? 34f : 0f);
        float editorHeight = ruleKindIndex switch
        {
            0 => isCalendarOpen ? 610f : 464f,
            2 => 428f,
            _ => 404f
        };

        float dipHeight = page switch
        {
            FlyoutPage.List => 90f + Math.Clamp(Math.Max(1, eventCount), 1, 6) * 48f,
            FlyoutPage.Editor => editorHeight,
            FlyoutPage.Settings => settingsHeight,
            _ => 320f
        };

        return (int)Math.Ceiling(Math.Min(dipHeight, MaxHeightDip) * dpiScale);
    }

    internal static (float ClipTop, float ClipBottom, float RowHeight) GetListMetrics(int heightPx, float dpiScale)
    {
        float headerH = 44f * dpiScale;
        float footerH = 34f * dpiScale;
        float cardTop = headerH + 2f * dpiScale;
        float cardBottom = heightPx - footerH - 4f * dpiScale;
        return (cardTop + 3f * dpiScale, cardBottom - 3f * dpiScale, 48f * dpiScale);
    }

    internal static Guid GetEventId(CountdownEvaluation eval) => eval.Value switch
    {
        UpcomingCountdown u => u.Event.Id,
        TodayCountdown t => t.Event.Id,
        OverdueCountdown o => o.Event.Id,
        ArchivedCountdown a => a.Event.Id,
        _ => throw new InvalidOperationException()
    };

    public FlyoutRenderResult Render(
        ID2D1HwndRenderTarget* hwndRt,
        int widthPx,
        int heightPx,
        float dpiScale,
        FlyoutPage page,
        IReadOnlyList<CountdownEvaluation> evaluations,
        Guid? activePinnedId,
        int scrollOffsetPx,
        EventEditorDraft draft,
        TaskbarSettings settings,
        DateTime nowLocal,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        string? statusToast,
        bool isTitleFocused = false,
        bool advancedSettingsOpen = false,
        ListDragState? dragState = null)
    {
        ID2D1RenderTarget* rt = (ID2D1RenderTarget*)hwndRt;
        List<FlyoutHitZone> zones = [];
        D2D_RECT_F? titleEditBox = null;

        hwndRt->BeginDraw();
        try
        {
            // Clear to transparent (0 alpha) when DWM Acrylic/Mica backdrop is active, or solid WinUI 3 base color
            D2D1_COLOR_F clearColor = palette.WindowCanvasBg;
            rt->Clear(&clearColor);

            switch (page)
            {
                case FlyoutPage.List:
                    RenderListPage(rt, widthPx, heightPx, dpiScale, evaluations, activePinnedId, scrollOffsetPx, settings, palette, hoverX, hoverY, dragState, zones);
                    break;
                case FlyoutPage.Editor:
                    titleEditBox = RenderEditorPage(rt, widthPx, heightPx, dpiScale, draft, nowLocal, palette, hoverX, hoverY, isTitleFocused, zones);
                    break;
                case FlyoutPage.Settings:
                    RenderSettingsPage(rt, widthPx, heightPx, dpiScale, settings, palette, hoverX, hoverY, statusToast, advancedSettingsOpen, zones);
                    break;
            }
        }
        finally
        {
            hwndRt->EndDraw();
        }

        return new FlyoutRenderResult(widthPx, heightPx, titleEditBox, zones);
    }

    private void RenderListPage(
        ID2D1RenderTarget* rt,
        int widthPx,
        int heightPx,
        float s,
        IReadOnlyList<CountdownEvaluation> evaluations,
        Guid? activePinnedId,
        int scrollOffsetPx,
        TaskbarSettings settings,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        ListDragState? dragState,
        List<FlyoutHitZone> zones)
    {
        float pad = 16f * s;
        float headerH = 44f * s;
        float footerH = 34f * s;

        IDWriteTextFormat* titleFmt = context.GetOrCreateTextFormat(15.5f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD);

        // WinUI 3 Flyout Title Header (no split chrome band)
        context.DrawText(rt, "倒数日", titleFmt, new D2D_RECT_F { left = pad, top = 2f * s, right = widthPx - pad - 68f * s, bottom = headerH }, palette.PrimaryText);

        var cfgBtn = new D2D_RECT_F { left = widthPx - pad - 28f * s, top = 8f * s, right = widthPx - pad, bottom = headerH - 8f * s };
        DrawGhostIconBtn(rt, cfgBtn, 4f * s, VectorIconKind.Gear, 14f * s, palette, hoverX, hoverY, palette.SecondaryText, strokeScale: s);
        zones.Add(new FlyoutHitZone(cfgBtn, FlyoutActionKind.OpenSettings, Tooltip: "设置"));

        var newBtn = new D2D_RECT_F { left = cfgBtn.left - 4f * s - 28f * s, top = 8f * s, right = cfgBtn.left - 4f * s, bottom = headerH - 8f * s };
        DrawGhostIconBtn(rt, newBtn, 4f * s, VectorIconKind.Plus, 14f * s, palette, hoverX, hoverY, palette.SecondaryText, strokeScale: s);
        zones.Add(new FlyoutHitZone(newBtn, FlyoutActionKind.OpenNewEditor, Tooltip: "新建倒数日"));

        // Elevated WinUI 3 Card container for ListView
        float cardTop = headerH + 2f * s;
        float cardBottom = heightPx - footerH - 4f * s;
        var listCard = new D2D_RECT_F { left = pad, top = cardTop, right = widthPx - pad, bottom = cardBottom };
        DrawWinUiCard(rt, listCard, 6f * s, palette);

        if (evaluations.Count == 0)
        {
            IDWriteTextFormat* emptyFmt = context.GetOrCreateTextFormat(12.5f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_NORMAL, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);
            context.DrawText(rt, "没有日程", emptyFmt, listCard, palette.SecondaryText);
        }
        else
        {
            var (clipTop, clipBottom, rowH) = GetListMetrics(heightPx, s);
            rt->PushAxisAlignedClip(new D2D_RECT_F { left = listCard.left + 1f, top = clipTop, right = listCard.right - 1f, bottom = clipBottom }, D2D1_ANTIALIAS_MODE.D2D1_ANTIALIAS_MODE_PER_PRIMITIVE);
            try
            {
                IDWriteTextFormat* nameFmt = context.GetOrCreateTextFormat(13f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_MEDIUM);
                IDWriteTextFormat* metaFmt = context.GetOrCreateTextFormat(11f * s);
                IDWriteTextFormat* badgeNumFmt = context.GetOrCreateTextFormat(12f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);

                int dragFromIdx = -1;
                if (dragState is { IsDragging: true } activeDrag && evaluations.Count > 1)
                {
                    for (int i = 0; i < evaluations.Count; i++)
                    {
                        if (GetEventId(evaluations[i]) == activeDrag.DraggedEventId)
                        {
                            dragFromIdx = i;
                            break;
                        }
                    }
                }

                if (dragFromIdx >= 0 && dragState is { IsDragging: true } drag)
                {
                    int targetIdx = Math.Clamp(drag.TargetIndex, 0, evaluations.Count - 1);
                    float targetSlotY = clipTop - scrollOffsetPx + (targetIdx * rowH);
                    if (targetSlotY + rowH >= clipTop && targetSlotY <= clipBottom)
                    {
                        var slotRect = new D2D_RECT_F
                        {
                            left = listCard.left + 4f * s,
                            top = targetSlotY + 3f * s,
                            right = listCard.right - 4f * s,
                            bottom = targetSlotY + rowH - 3f * s
                        };
                        D2DRenderContext.FillRoundedRect(rt, slotRect, 4f * s, palette.AccentSoftBg);
                        D2DRenderContext.DrawRoundedRect(rt, slotRect, 4f * s, FluentThemePalette.WithAlpha(palette.Accent, 0.45f), 1f);
                    }

                    for (int i = 0; i < evaluations.Count; i++)
                    {
                        if (i == dragFromIdx)
                        {
                            continue;
                        }

                        int visualSlot = i;
                        if (dragFromIdx < targetIdx && i > dragFromIdx && i <= targetIdx)
                        {
                            visualSlot = i - 1;
                        }
                        else if (dragFromIdx > targetIdx && i >= targetIdx && i < dragFromIdx)
                        {
                            visualSlot = i + 1;
                        }

                        float rowY = clipTop - scrollOffsetPx + (visualSlot * rowH);
                        var rowRect = new D2D_RECT_F { left = listCard.left, top = rowY, right = listCard.right, bottom = rowY + rowH };
                        if (rowRect.bottom >= clipTop && rowRect.top <= clipBottom)
                        {
                            bool drawBottomLine = visualSlot < evaluations.Count - 1 && visualSlot != targetIdx - 1;
                            RenderWinUiListRow(rt, rowRect, s, evaluations[i], activePinnedId, drawBottomLine, palette, hoverX, hoverY, nameFmt, metaFmt, badgeNumFmt, zones, suppressHover: true);
                        }
                    }

                    float floatingTop = Math.Clamp(drag.FloatingTopPx, clipTop - 2f * s, Math.Max(clipTop - 2f * s, clipBottom - rowH + 2f * s));
                    var dragRect = new D2D_RECT_F { left = listCard.left, top = floatingTop, right = listCard.right, bottom = floatingTop + rowH };
                    RenderWinUiListRow(rt, dragRect, s, evaluations[dragFromIdx], activePinnedId, drawBottomLine: false, palette, hoverX, hoverY, nameFmt, metaFmt, badgeNumFmt, zones, suppressHover: true, isDragged: true);
                }
                else
                {
                    float y = clipTop - scrollOffsetPx;
                    for (int i = 0; i < evaluations.Count; i++)
                    {
                        var rowRect = new D2D_RECT_F { left = listCard.left, top = y, right = listCard.right, bottom = y + rowH };
                        if (rowRect.bottom >= clipTop && rowRect.top <= clipBottom)
                        {
                            bool drawBottomLine = i < evaluations.Count - 1;
                            RenderWinUiListRow(rt, rowRect, s, evaluations[i], activePinnedId, drawBottomLine, palette, hoverX, hoverY, nameFmt, metaFmt, badgeNumFmt, zones);
                        }

                        y += rowH;
                    }
                }
            }
            finally
            {
                rt->PopAxisAlignedClip();
            }
        }

        // Seamless bottom action bar
        float footTop = heightPx - footerH;
        float footBtnSize = 24f * s;
        float footBtnTop = footTop + 5f * s;

        var compactBtn = new D2D_RECT_F { left = widthPx - pad - footBtnSize, top = footBtnTop, right = widthPx - pad, bottom = footBtnTop + footBtnSize };
        var (compactIcon, compactTooltip) = settings.Compact switch
        {
            CompactMode.AlwaysCompact => (VectorIconKind.CompactCollapse, "外观模式：始终紧凑"),
            CompactMode.AlwaysExpanded => (VectorIconKind.CompactExpand, "外观模式：始终展开"),
            _ => (VectorIconKind.CompactAuto, "外观模式：自动")
        };
        D2D1_COLOR_F compactColor = settings.Compact == CompactMode.AlwaysCompact ? palette.Accent : palette.SecondaryText;
        DrawGhostIconBtn(rt, compactBtn, 4f * s, compactIcon, 13.5f * s, palette, hoverX, hoverY, compactColor, strokeScale: s);
        zones.Add(new FlyoutHitZone(compactBtn, FlyoutActionKind.CycleCompactMode, Tooltip: compactTooltip));

        var anchorBtn = new D2D_RECT_F { left = compactBtn.left - 4f * s - footBtnSize, top = footBtnTop, right = compactBtn.left - 4f * s, bottom = footBtnTop + footBtnSize };
        var (anchorIcon, anchorTooltip) = settings.Anchor switch
        {
            DockAnchor.TrayLeft => (VectorIconKind.DockTrayLeft, "停靠位置：托盘左侧"),
            DockAnchor.CustomOffset => (VectorIconKind.DockCustomOffset, $"停靠位置：自定义 ({settings.CustomOffsetX}px)"),
            _ => (VectorIconKind.DockLeft, "停靠位置：任务栏左侧")
        };
        DrawGhostIconBtn(rt, anchorBtn, 4f * s, anchorIcon, 13.5f * s, palette, hoverX, hoverY, palette.SecondaryText, strokeScale: s);
        zones.Add(new FlyoutHitZone(anchorBtn, FlyoutActionKind.CycleAnchor, Tooltip: anchorTooltip));
    }

    private void RenderWinUiListRow(
        ID2D1RenderTarget* rt,
        D2D_RECT_F row,
        float s,
        CountdownEvaluation eval,
        Guid? activePinnedId,
        bool drawBottomLine,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        IDWriteTextFormat* nameFmt,
        IDWriteTextFormat* metaFmt,
        IDWriteTextFormat* badgeFmt,
        List<FlyoutHitZone> zones,
        bool suppressHover = false,
        bool isDragged = false)
    {
        bool hovered = !suppressHover && HitTest(row, hoverX, hoverY);
        var (iconKind, title, numText, unitText, statusFg, statusBg, urgency) = TaskbarWidgetRenderer.ExtractDisplayParts(eval, palette);

        CountdownItem item = eval.Value switch
        {
            UpcomingCountdown u => u.Event,
            TodayCountdown t => t.Event,
            OverdueCountdown o => o.Event,
            ArchivedCountdown a => a.Event,
            _ => throw new InvalidOperationException()
        };

        string subDate = eval.Value switch
        {
            UpcomingCountdown u => u.SecondaryDateLabel,
            TodayCountdown t => t.SecondaryDateLabel,
            OverdueCountdown o => o.SecondaryDateLabel,
            _ => ""
        };

        bool isActive = activePinnedId == item.Id;

        if (isDragged)
        {
            var card = new D2D_RECT_F { left = row.left + 4f * s, top = row.top + 3f * s, right = row.right - 4f * s, bottom = row.bottom - 3f * s };
            D2DRenderContext.FillRoundedRect(rt, card, 4f * s, palette.ControlSurfaceBg);
            D2DRenderContext.DrawRoundedRect(rt, card, 4f * s, FluentThemePalette.WithAlpha(palette.Accent, 0.72f), 1.25f);
        }
        else if (hovered || isActive)
        {
            var highlight = new D2D_RECT_F { left = row.left + 4f * s, top = row.top + 3f * s, right = row.right - 4f * s, bottom = row.bottom - 3f * s };
            D2DRenderContext.FillRoundedRect(rt, highlight, 4f * s, hovered ? palette.FlyoutRowHoverBg : palette.FlyoutRowSelectedBg);
        }

        // Signature WinUI 3 ListView vertical Accent selection indicator pill (3x16 DIP)
        if (isActive)
        {
            var pill = new D2D_RECT_F
            {
                left = row.left + 4f * s,
                top = row.top + ((row.bottom - row.top - 16f * s) / 2f),
                right = row.left + 7f * s,
                bottom = row.top + ((row.bottom - row.top + 16f * s) / 2f)
            };
            D2DRenderContext.FillRoundedRect(rt, pill, 1.5f * s, palette.Accent);
        }

        if (drawBottomLine && !hovered)
        {
            D2DRenderContext.DrawLine(rt, row.left + 12f * s, row.bottom - 0.5f, row.right - 12f * s, row.bottom - 0.5f, palette.Divider, 1f);
        }

        float innerPad = 14f * s;
        float iconSize = 14f * s;
        float iconTop = row.top + (row.bottom - row.top - iconSize) / 2f;
        D2D1_COLOR_F iconColor = item.Accent == AccentPreset.System
            ? (isActive ? palette.Accent : palette.SecondaryText)
            : FluentThemePalette.ResolveEventDotColor(item.Accent, palette);
        VectorIcons.Draw(context, rt, iconKind, row.left + innerPad, iconTop, iconSize, iconColor, s);

        string badgeFull = string.IsNullOrEmpty(unitText) ? numText : $"{numText} {unitText}";
        bool showStatusPill = urgency != UrgencyLevel.Normal;
        float badgeW = context.MeasureTextWidth(badgeFull, badgeFmt, tabularFigures: true) + (showStatusPill ? 14f * s : 4f * s);
        if (showStatusPill)
        {
            badgeW = Math.Max(46f * s, badgeW);
        }

        float rightEdge = row.right - innerPad;
        float badgeH = 22f * s;
        float badgeTop = row.top + (row.bottom - row.top - badgeH) / 2f;
        var badgeRect = new D2D_RECT_F { left = rightEdge - badgeW, top = badgeTop, right = rightEdge, bottom = badgeTop + badgeH };
        if (showStatusPill)
        {
            D2DRenderContext.FillRoundedRect(rt, badgeRect, 4f * s, statusBg);
            context.DrawText(rt, badgeFull, badgeFmt, badgeRect, statusFg, tabularFigures: true);
        }
        else
        {
            IDWriteTextFormat* rightFmt = context.GetOrCreateTextFormat(12.5f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_TRAILING);
            D2D1_COLOR_F textColor = eval.Value is OverdueCountdown { IsPositiveAnniversary: true } ? statusFg : palette.PrimaryText;
            context.DrawText(rt, badgeFull, rightFmt, badgeRect, textColor, tabularFigures: true);
        }

        float textRight = badgeRect.left - 8f * s;

        if (hovered)
        {
            float actSize = 24f * s;
            float gap = 3f * s;
            float actTop = row.top + (row.bottom - row.top - actSize) / 2f;
            var editBtn = new D2D_RECT_F { left = badgeRect.left - 6f * s - actSize, top = actTop, right = badgeRect.left - 6f * s, bottom = actTop + actSize };
            var pinBtn = new D2D_RECT_F { left = editBtn.left - gap - actSize, top = actTop, right = editBtn.left - gap, bottom = actTop + actSize };

            DrawGhostIconBtn(rt, pinBtn, 4f * s, VectorIconKind.Pin, 12.5f * s, palette, hoverX, hoverY, item.PinnedToTaskbar ? palette.Accent : palette.SecondaryText, item.PinnedToTaskbar, strokeScale: s);
            DrawGhostIconBtn(rt, editBtn, 4f * s, VectorIconKind.Pencil, 12.5f * s, palette, hoverX, hoverY, palette.SecondaryText, strokeScale: s);

            zones.Add(new FlyoutHitZone(pinBtn, FlyoutActionKind.TogglePinEvent, EventId: item.Id, Tooltip: item.PinnedToTaskbar ? "取消置顶" : "置顶到任务栏"));
            zones.Add(new FlyoutHitZone(editBtn, FlyoutActionKind.EditEvent, EventId: item.Id, Tooltip: "编辑"));

            textRight = pinBtn.left - 6f * s;
        }
        else if (item.PinnedToTaskbar)
        {
            float dotX = badgeRect.left - 8f * s;
            float dotY = row.top + (row.bottom - row.top) / 2f;
            D2DRenderContext.FillEllipse(rt, dotX, dotY, 2f * s, 2f * s, isActive ? palette.Accent : palette.MutedText);
            textRight = dotX - 6f * s;
        }

        if (!suppressHover)
        {
            zones.Add(new FlyoutHitZone(row, FlyoutActionKind.SelectPinnedEvent, EventId: item.Id));
        }

        float textLeft = row.left + innerPad + iconSize + 10f * s;
        context.DrawText(rt, title, nameFmt, new D2D_RECT_F { left = textLeft, top = row.top + 6f * s, right = textRight, bottom = row.top + 25f * s }, palette.PrimaryText);
        context.DrawText(rt, subDate, metaFmt, new D2D_RECT_F { left = textLeft, top = row.top + 25f * s, right = textRight, bottom = row.top + 42f * s }, palette.SecondaryText);
    }

    private D2D_RECT_F RenderEditorPage(
        ID2D1RenderTarget* rt,
        int widthPx,
        int heightPx,
        float s,
        EventEditorDraft draft,
        DateTime nowLocal,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        bool isTitleFocused,
        List<FlyoutHitZone> zones)
    {
        float pad = 16f * s;
        float headerH = 42f * s;
        float footerH = 50f * s;

        IDWriteTextFormat* headerFmt = context.GetOrCreateTextFormat(15f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD);
        IDWriteTextFormat* labelFmt = context.GetOrCreateTextFormat(11.5f * s);
        IDWriteTextFormat* btnFmt = context.GetOrCreateTextFormat(11.5f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_MEDIUM, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);

        // Seamless WinUI 3 header
        var backBtn = new D2D_RECT_F { left = pad - 4f * s, top = 7f * s, right = pad + 52f * s, bottom = headerH - 7f * s };
        DrawGhostTextIconBtn(rt, backBtn, 4f * s, VectorIconKind.ChevronLeft, "返回", btnFmt, palette, hoverX, hoverY, s);
        zones.Add(new FlyoutHitZone(backBtn, FlyoutActionKind.BackToList));

        string titleText = draft.EditingEventId is null ? "新建倒数日" : "编辑倒数日";
        context.DrawText(rt, titleText, headerFmt, new D2D_RECT_F { left = backBtn.right + 8f * s, top = 0, right = widthPx - pad, bottom = headerH }, palette.PrimaryText);

        float y = headerH + 2f * s;

        // 1. WinUI 3 TextBox (ControlSurfaceBg + 2px bottom Accent focus line)
        context.DrawText(rt, "名称", labelFmt, new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + 16f * s }, palette.SecondaryText);
        y += 18f * s;
        var titleBoxFrame = new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + 30f * s };
        D2DRenderContext.FillRoundedRect(rt, titleBoxFrame, 4f * s, palette.ControlSurfaceBg);
        DrawWinUiTextBoxBorder(rt, titleBoxFrame, 4f * s, isTitleFocused, palette);
        var editInnerRect = new D2D_RECT_F { left = titleBoxFrame.left + 9f * s, top = titleBoxFrame.top + 4f * s, right = titleBoxFrame.right - 9f * s, bottom = titleBoxFrame.bottom - 4f * s };

        // 2. Monochrome icon selector
        y += 38f * s;
        context.DrawText(rt, "图标", labelFmt, new D2D_RECT_F { left = pad, top = y, right = pad + 42f * s, bottom = y + 26f * s }, palette.SecondaryText);
        float iconStart = pad + 44f * s;
        float iconSlotW = (widthPx - pad - iconStart - (7 * 4f * s)) / 8f;
        VectorIconKind selectedKind = VectorIcons.ResolveEventIcon(draft.IconGlyph);
        for (int i = 0; i < VectorIcons.EventIconChoices.Length; i++)
        {
            var (key, kind, _) = VectorIcons.EventIconChoices[i];
            float x = iconStart + i * (iconSlotW + 4f * s);
            var r = new D2D_RECT_F { left = x, top = y, right = x + iconSlotW, bottom = y + 26f * s };
            bool sel = selectedKind == kind;
            if (sel)
            {
                D2DRenderContext.FillRoundedRect(rt, r, 4f * s, palette.AccentSoftBg);
                float barW = 12f * s;
                D2DRenderContext.FillRoundedRect(rt, new D2D_RECT_F { left = x + (iconSlotW - barW) / 2f, top = r.bottom - 2.5f * s, right = x + (iconSlotW + barW) / 2f, bottom = r.bottom - 0.5f * s }, 1f * s, palette.Accent);
            }
            else if (HitTest(r, hoverX, hoverY))
            {
                D2DRenderContext.FillRoundedRect(rt, r, 4f * s, palette.FlyoutRowHoverBg);
            }

            float isize = 13.5f * s;
            VectorIcons.Draw(context, rt, kind, x + (iconSlotW - isize) / 2f, y + (26f * s - isize) / 2f - (sel ? 1f * s : 0f), isize, sel ? palette.Accent : palette.SecondaryText, s);
            zones.Add(new FlyoutHitZone(r, FlyoutActionKind.SelectGlyph, StringParam: key));
        }

        // 3. Rule Kind WinUI Segmented control
        y += 36f * s;
        context.DrawText(rt, "重复周期", labelFmt, new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + 16f * s }, palette.SecondaryText);
        y += 18f * s;
        var segRect = new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + 28f * s };
        DrawWinUiSegmentedTrack(rt, segRect, 4f * s, palette);
        float tabW = (segRect.right - segRect.left - 4f * s) / 5f;
        for (int i = 0; i < RuleLabels.Length; i++)
        {
            float x = segRect.left + 2f * s + i * tabW;
            var r = new D2D_RECT_F { left = x, top = segRect.top + 2f * s, right = x + tabW, bottom = segRect.bottom - 2f * s };
            bool sel = draft.RuleKindIndex == i;
            if (sel)
            {
                D2DRenderContext.FillRoundedRect(rt, r, 3.5f * s, palette.ControlSurfaceBg);
                DrawWinUiControlBevel(rt, r, 3.5f * s, palette);
            }
            else if (HitTest(r, hoverX, hoverY))
            {
                D2DRenderContext.FillRoundedRect(rt, r, 3.5f * s, palette.FlyoutRowHoverBg);
            }

            context.DrawText(rt, RuleLabels[i], btnFmt, r, sel ? palette.PrimaryText : palette.SecondaryText);
            zones.Add(new FlyoutHitZone(r, FlyoutActionKind.SelectRuleKind, IntParam: i));
        }

        // 4. Unified Date strip, optional CalendarView & Time strip
        y += 36f * s;
        if (draft.RuleKindIndex == 4)
        {
            float wdW = (widthPx - (pad * 2) - (6 * 4f * s)) / 7f;
            for (int d = 0; d < 7; d++)
            {
                float x = pad + d * (wdW + 4f * s);
                var r = new D2D_RECT_F { left = x, top = y, right = x + wdW, bottom = y + 26f * s };
                bool sel = (int)draft.WeeklyDay == d;
                DrawSoftChip(rt, r, 4f * s, "周" + WeekdayLabels[d], btnFmt, palette, hoverX, hoverY, sel);
                zones.Add(new FlyoutHitZone(r, FlyoutActionKind.SelectWeekday, IntParam: d));
            }

            y += 34f * s;
        }
        else
        {
            if (draft.RuleKindIndex == 0)
            {
                float calW = 46f * s;
                float stripW = widthPx - (pad * 2) - calW - 6f * s;
                DrawUnifiedStepperStrip(
                    rt, pad, y, stripW, 26f * s, s, btnFmt, palette, hoverX, hoverY, zones,
                    [
                        ($"{draft.Year}年", FlyoutActionKind.StepYear, 1.12f),
                        ($"{draft.Month}月", FlyoutActionKind.StepMonth, 0.94f),
                        ($"{draft.Day}日", FlyoutActionKind.StepDay, 0.94f)
                    ]);

                var calBtn = new D2D_RECT_F { left = pad + stripW + 6f * s, top = y, right = widthPx - pad, bottom = y + 26f * s };
                DrawSoftChip(rt, calBtn, 4f * s, draft.IsCalendarPopupOpen ? "收起" : "日历", btnFmt, palette, hoverX, hoverY, draft.IsCalendarPopupOpen);
                zones.Add(new FlyoutHitZone(calBtn, FlyoutActionKind.ToggleCalendarPopup));
            }
            else if (draft.RuleKindIndex is 1 or 2)
            {
                string mLabel = draft.RuleKindIndex == 2 ? $"农{draft.Month}月" : $"{draft.Month}月";
                string dLabel = draft.RuleKindIndex == 2 && draft.Day <= 10 ? $"初{draft.Day}" : $"{draft.Day}日";
                float leapW = draft.RuleKindIndex == 2 ? 56f * s : 0f;
                float stripW = draft.RuleKindIndex == 2 ? widthPx - (pad * 2) - leapW - 6f * s : 210f * s;

                DrawUnifiedStepperStrip(
                    rt, pad, y, stripW, 26f * s, s, btnFmt, palette, hoverX, hoverY, zones,
                    [
                        (mLabel, FlyoutActionKind.StepMonth, 1.0f),
                        (dLabel, FlyoutActionKind.StepDay, 1.0f)
                    ]);

                if (draft.RuleKindIndex == 2)
                {
                    var leapBtn = new D2D_RECT_F { left = pad + stripW + 6f * s, top = y, right = widthPx - pad, bottom = y + 26f * s };
                    DrawSoftChip(rt, leapBtn, 4f * s, "闰月", btnFmt, palette, hoverX, hoverY, draft.IsLeapMonth);
                    zones.Add(new FlyoutHitZone(leapBtn, FlyoutActionKind.ToggleLeapMonth));
                }
            }
            else
            {
                DrawUnifiedStepperStrip(
                    rt, pad, y, 120f * s, 26f * s, s, btnFmt, palette, hoverX, hoverY, zones,
                    [($"{draft.Day}日", FlyoutActionKind.StepDay, 1.0f)]);
            }

            y += 32f * s;

            if (draft.RuleKindIndex == 0)
            {
                (string Label, int Days)[] presets = [("+7天", 7), ("+30天", 30), ("+100天", 100), ("年底", -1)];
                float pW = (widthPx - (pad * 2) - (3 * 6f * s)) / 4f;
                for (int i = 0; i < presets.Length; i++)
                {
                    float x = pad + i * (pW + 6f * s);
                    var r = new D2D_RECT_F { left = x, top = y, right = x + pW, bottom = y + 22f * s };
                    DrawSoftChip(rt, r, 4f * s, presets[i].Label, btnFmt, palette, hoverX, hoverY, selected: false);
                    zones.Add(new FlyoutHitZone(r, FlyoutActionKind.ApplyQuickPresetDays, IntParam: presets[i].Days));
                }

                y += 28f * s;

                if (draft.IsCalendarPopupOpen)
                {
                    RenderWinUiCalendarView(rt, pad, y, widthPx - (pad * 2), 140f * s, s, draft, DateOnly.FromDateTime(nowLocal), palette, hoverX, hoverY, btnFmt, zones);
                    y += 146f * s;
                }

                context.DrawText(rt, "时刻", labelFmt, new D2D_RECT_F { left = pad, top = y, right = pad + 32f * s, bottom = y + 24f * s }, palette.SecondaryText);
                float tX = pad + 34f * s;
                DrawUnifiedStepperStrip(
                    rt, tX, y, 134f * s, 24f * s, s, btnFmt, palette, hoverX, hoverY, zones,
                    [
                        ($"{draft.Hour:00}时", FlyoutActionKind.StepHour, 1.0f),
                        ($"{draft.Minute:00}分", FlyoutActionKind.StepMinute, 1.0f)
                    ]);

                (string Label, int Packed)[] quickTimes = [("09:00", 900), ("18:00", 1800), ("00:00", 0)];
                float qtStart = tX + 140f * s;
                float qtW = (widthPx - pad - qtStart - (2 * 4f * s)) / 3f;
                int currentHm = (draft.Hour * 100) + draft.Minute;
                for (int i = 0; i < quickTimes.Length; i++)
                {
                    float x = qtStart + i * (qtW + 4f * s);
                    var qtRect = new D2D_RECT_F { left = x, top = y, right = x + qtW, bottom = y + 24f * s };
                    DrawSoftChip(rt, qtRect, 4f * s, quickTimes[i].Label, btnFmt, palette, hoverX, hoverY, currentHm == quickTimes[i].Packed);
                    zones.Add(new FlyoutHitZone(qtRect, FlyoutActionKind.ApplyQuickTime, IntParam: quickTimes[i].Packed));
                }

                y += 30f * s;
            }
            else if (draft.RuleKindIndex == 2)
            {
                var previewItem = new CountdownItem { Title = draft.Title, Rule = draft.BuildRule() };
                var (nextSolar, _) = Core.Scheduling.CountdownCalculator.ResolveTargetOccurrence(previewItem.Rule, DateOnly.FromDateTime(nowLocal), nowLocal);
                context.DrawText(rt, $"下次公历：{nextSolar:yyyy-MM-dd}", labelFmt, new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + 20f * s }, palette.SecondaryText);
                y += 24f * s;
            }
        }

        // 5. Display Mode Segmented control
        context.DrawText(rt, "计数单位", labelFmt, new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + 16f * s }, palette.SecondaryText);
        y += 18f * s;
        var modeSeg = new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + 26f * s };
        DrawWinUiSegmentedTrack(rt, modeSeg, 4f * s, palette);
        float modeW = (modeSeg.right - modeSeg.left - 4f * s) / 3f;
        for (int i = 0; i < DisplayModeLabels.Length; i++)
        {
            float x = modeSeg.left + 2f * s + i * modeW;
            var r = new D2D_RECT_F { left = x, top = modeSeg.top + 2f * s, right = x + modeW, bottom = modeSeg.bottom - 2f * s };
            bool sel = (int)draft.DisplayMode == i;
            if (sel)
            {
                D2DRenderContext.FillRoundedRect(rt, r, 3.5f * s, palette.ControlSurfaceBg);
                DrawWinUiControlBevel(rt, r, 3.5f * s, palette);
            }
            else if (HitTest(r, hoverX, hoverY))
            {
                D2DRenderContext.FillRoundedRect(rt, r, 3.5f * s, palette.FlyoutRowHoverBg);
            }

            context.DrawText(rt, DisplayModeLabels[i], btnFmt, r, sel ? palette.PrimaryText : palette.SecondaryText);
            zones.Add(new FlyoutHitZone(r, FlyoutActionKind.SelectDisplayMode, IntParam: i));
        }

        // 6. Warning threshold + conditional Overdue behavior
        y += 34f * s;
        context.DrawText(rt, "提前提醒", labelFmt, new D2D_RECT_F { left = pad, top = y, right = pad + 52f * s, bottom = y + 24f * s }, palette.SecondaryText);
        DrawUnifiedStepperStrip(rt, pad + 54f * s, y, 88f * s, 24f * s, s, btnFmt, palette, hoverX, hoverY, zones, [($"{draft.WarningDaysThreshold} 天", FlyoutActionKind.StepWarningDays, 1.0f)]);

        if (draft.RuleKindIndex == 0)
        {
            context.DrawText(rt, "到期后", labelFmt, new D2D_RECT_F { left = widthPx - pad - 130f * s, top = y, right = widthPx - pad - 88f * s, bottom = y + 24f * s }, palette.SecondaryText);
            var overdueBtn = new D2D_RECT_F { left = widthPx - pad - 86f * s, top = y, right = widthPx - pad, bottom = y + 24f * s };
            string overdueLabel = draft.OverdueBehavior switch
            {
                OverdueBehavior.HideAfterTarget => "自动隐藏",
                OverdueBehavior.CountUpAsAnniversary => "正数纪念",
                _ => "显示已过"
            };
            DrawSoftChip(rt, overdueBtn, 4f * s, overdueLabel, btnFmt, palette, hoverX, hoverY, draft.OverdueBehavior != OverdueBehavior.ShowElapsedDays);
            zones.Add(new FlyoutHitZone(overdueBtn, FlyoutActionKind.CycleOverdueBehavior));
        }

        // 7. Accent dots + WinUI 3 ToggleSwitch
        y += 34f * s;
        for (int i = 0; i < AccentOrder.Length; i++)
        {
            float cx = pad + 10f * s + i * 24f * s;
            float cy = y + 12f * s;
            D2D1_COLOR_F swatch = FluentThemePalette.ResolveEventDotColor(AccentOrder[i], palette);
            D2DRenderContext.FillEllipse(rt, cx, cy, 6f * s, 6f * s, swatch);
            if (draft.Accent == AccentOrder[i])
            {
                D2DRenderContext.DrawRoundedRect(rt, new D2D_RECT_F { left = cx - 9f * s, top = cy - 9f * s, right = cx + 9f * s, bottom = cy + 9f * s }, 9f * s, palette.PrimaryText, 1.25f);
            }

            zones.Add(new FlyoutHitZone(new D2D_RECT_F { left = cx - 10f * s, top = cy - 10f * s, right = cx + 10f * s, bottom = cy + 10f * s }, FlyoutActionKind.SelectAccent, IntParam: (int)AccentOrder[i]));
        }

        var pinRow = new D2D_RECT_F { left = widthPx - pad - 116f * s, top = y, right = widthPx - pad, bottom = y + 24f * s };
        context.DrawText(rt, "置顶任务栏", labelFmt, new D2D_RECT_F { left = pinRow.left, top = pinRow.top, right = pinRow.right - 44f * s, bottom = pinRow.bottom }, palette.SecondaryText);
        bool pinHover = HitTest(pinRow, hoverX, hoverY);
        DrawWinUiToggleSwitch(rt, pinRow.right - 40f * s, pinRow.top + 2f * s, s, draft.PinnedToTaskbar, palette, pinHover);
        zones.Add(new FlyoutHitZone(pinRow, FlyoutActionKind.ToggleDraftPinned));

        // Seamless WinUI 3 bottom action bar
        float footTop = heightPx - footerH;
        D2DRenderContext.DrawLine(rt, pad, footTop, widthPx - pad, footTop, palette.Divider, 1f);

        if (draft.EditingEventId is not null)
        {
            var deleteBtn = new D2D_RECT_F { left = pad, top = footTop + 10f * s, right = pad + 54f * s, bottom = heightPx - 10f * s };
            if (HitTest(deleteBtn, hoverX, hoverY))
            {
                D2DRenderContext.FillRoundedRect(rt, deleteBtn, 4f * s, palette.OverdueSoftBg);
            }

            context.DrawText(rt, "删除", btnFmt, deleteBtn, palette.Overdue);
            zones.Add(new FlyoutHitZone(deleteBtn, FlyoutActionKind.DeleteDraftEvent));
        }

        var saveBtn = new D2D_RECT_F { left = widthPx - pad - 80f * s, top = footTop + 10f * s, right = widthPx - pad, bottom = heightPx - 10f * s };
        var cancelBtn = new D2D_RECT_F { left = saveBtn.left - 74f * s, top = footTop + 10f * s, right = saveBtn.left - 8f * s, bottom = heightPx - 10f * s };

        DrawWinUiStandardButton(rt, cancelBtn, 4f * s, "取消", btnFmt, palette, hoverX, hoverY);
        DrawPrimaryButton(rt, saveBtn, 4f * s, "保存", btnFmt, palette, hoverX, hoverY);

        zones.Add(new FlyoutHitZone(cancelBtn, FlyoutActionKind.BackToList));
        zones.Add(new FlyoutHitZone(saveBtn, FlyoutActionKind.SaveDraft));

        return editInnerRect;
    }

    private void RenderWinUiCalendarView(
        ID2D1RenderTarget* rt,
        float x,
        float y,
        float width,
        float height,
        float s,
        EventEditorDraft draft,
        DateOnly today,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        IDWriteTextFormat* btnFmt,
        List<FlyoutHitZone> zones)
    {
        var box = new D2D_RECT_F { left = x, top = y, right = x + width, bottom = y + height };
        DrawWinUiCard(rt, box, 8f * s, palette);

        int viewYear = Math.Clamp(draft.CalendarViewYear, 1900, 2100);
        int viewMonth = Math.Clamp(draft.CalendarViewMonth, 1, 12);

        float navH = 24f * s;
        var prevBtn = new D2D_RECT_F { left = x + 6f * s, top = y + 3f * s, right = x + 30f * s, bottom = y + navH };
        var nextBtn = new D2D_RECT_F { left = x + width - 30f * s, top = y + 3f * s, right = x + width - 6f * s, bottom = y + navH };
        DrawGhostIconBtn(rt, prevBtn, 4f * s, VectorIconKind.ChevronLeft, 11f * s, palette, hoverX, hoverY, palette.SecondaryText);
        DrawGhostIconBtn(rt, nextBtn, 4f * s, VectorIconKind.ChevronRight, 11f * s, palette, hoverX, hoverY, palette.SecondaryText);
        zones.Add(new FlyoutHitZone(prevBtn, FlyoutActionKind.StepCalendarMonth, IntParam: -1));
        zones.Add(new FlyoutHitZone(nextBtn, FlyoutActionKind.StepCalendarMonth, IntParam: 1));

        context.DrawText(rt, $"{viewYear}年 {viewMonth}月", btnFmt, new D2D_RECT_F { left = prevBtn.right, top = y + 2f * s, right = nextBtn.left, bottom = y + navH }, palette.PrimaryText);

        float innerX = x + 8f * s;
        float cellW = (width - 16f * s) / 7f;
        float weekY = y + navH;
        IDWriteTextFormat* calFmt = context.GetOrCreateTextFormat(10.5f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_NORMAL, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);
        for (int c = 0; c < 7; c++)
        {
            context.DrawText(rt, CalendarHeaderWeekdays[c], calFmt, new D2D_RECT_F { left = innerX + c * cellW, top = weekY, right = innerX + (c + 1) * cellW, bottom = weekY + 14f * s }, palette.MutedText);
        }

        float gridY = weekY + 14f * s;
        float cellH = (height - navH - 18f * s) / 6f;
        float circleR = Math.Min(cellW, cellH) * 0.44f;
        var first = new DateOnly(viewYear, viewMonth, 1);
        int leading = ((int)first.DayOfWeek + 6) % 7;
        DateOnly gridStart = first.AddDays(-leading);

        for (int idx = 0; idx < 42; idx++)
        {
            int row = idx / 7;
            int col = idx % 7;
            DateOnly d = gridStart.AddDays(idx);
            var cellRect = new D2D_RECT_F
            {
                left = innerX + col * cellW,
                top = gridY + row * cellH,
                right = innerX + (col + 1) * cellW,
                bottom = gridY + (row + 1) * cellH
            };

            float cx = (cellRect.left + cellRect.right) / 2f;
            float cy = (cellRect.top + cellRect.bottom) / 2f;
            bool inMonth = d.Month == viewMonth;
            bool isSelected = d.Year == draft.Year && d.Month == draft.Month && d.Day == draft.Day;
            bool isToday = d == today;
            bool isHovered = HitTest(cellRect, hoverX, hoverY);

            if (isSelected)
            {
                D2DRenderContext.FillEllipse(rt, cx, cy, circleR, circleR, palette.Accent);
            }
            else if (isHovered)
            {
                D2DRenderContext.FillEllipse(rt, cx, cy, circleR, circleR, palette.FlyoutRowHoverBg);
            }

            if (isToday && !isSelected)
            {
                D2DRenderContext.DrawRoundedRect(rt, new D2D_RECT_F { left = cx - circleR, top = cy - circleR, right = cx + circleR, bottom = cy + circleR }, circleR, palette.Accent, 1f);
            }

            D2D1_COLOR_F fg = isSelected
                ? palette.BadgeTextOnAccent
                : (inMonth ? palette.PrimaryText : palette.MutedText);

            context.DrawText(rt, d.Day.ToString(System.Globalization.CultureInfo.InvariantCulture), calFmt, cellRect, fg, tabularFigures: true);
            int packedDate = (d.Year * 10000) + (d.Month * 100) + d.Day;
            zones.Add(new FlyoutHitZone(cellRect, FlyoutActionKind.PickCalendarDate, IntParam: packedDate));
        }
    }

    private void RenderSettingsPage(
        ID2D1RenderTarget* rt,
        int widthPx,
        int heightPx,
        float s,
        TaskbarSettings settings,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        string? statusToast,
        bool advancedOpen,
        List<FlyoutHitZone> zones)
    {
        float pad = 16f * s;
        float headerH = 42f * s;

        IDWriteTextFormat* headerFmt = context.GetOrCreateTextFormat(15f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD);
        IDWriteTextFormat* labelFmt = context.GetOrCreateTextFormat(12f * s);
        IDWriteTextFormat* btnFmt = context.GetOrCreateTextFormat(11.5f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_MEDIUM, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);

        var backBtn = new D2D_RECT_F { left = pad - 4f * s, top = 7f * s, right = pad + 52f * s, bottom = headerH - 7f * s };
        DrawGhostTextIconBtn(rt, backBtn, 4f * s, VectorIconKind.ChevronLeft, "返回", btnFmt, palette, hoverX, hoverY, s);
        zones.Add(new FlyoutHitZone(backBtn, FlyoutActionKind.BackToList));

        context.DrawText(rt, "设置", headerFmt, new D2D_RECT_F { left = backBtn.right + 8f * s, top = 0, right = widthPx - pad, bottom = headerH }, palette.PrimaryText);

        float y = headerH + 2f * s;

        // Card 1: Layout & Appearance SettingsCard group
        float card1H = (4 * 36f * s) + (settings.Anchor == DockAnchor.CustomOffset ? 32f * s : 0f);
        var card1 = new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + card1H };
        DrawWinUiCard(rt, card1, 6f * s, palette);

        string anchorVal = settings.Anchor switch
        {
            DockAnchor.TrayLeft => "托盘左侧",
            DockAnchor.CustomOffset => $"自定义 ({settings.CustomOffsetX})",
            _ => "任务栏左侧"
        };
        DrawWinUiComboRow(rt, card1.left, card1.right, ref y, 36f * s, s, "停靠位置", anchorVal, labelFmt, btnFmt, palette, hoverX, hoverY, FlyoutActionKind.CycleAnchor, zones);

        if (settings.Anchor == DockAnchor.CustomOffset)
        {
            float rowH = 32f * s;
            context.DrawText(rt, "水平偏移 (px)", labelFmt, new D2D_RECT_F { left = card1.left + 12f * s, top = y, right = card1.right - 140f * s, bottom = y + rowH }, palette.SecondaryText);
            DrawUnifiedStepperStrip(rt, card1.right - 12f * s - 124f * s, y + 4f * s, 124f * s, 24f * s, s, btnFmt, palette, hoverX, hoverY, zones, [($"X: {settings.CustomOffsetX}", FlyoutActionKind.StepCustomOffset, 1.0f)]);
            D2DRenderContext.DrawLine(rt, card1.left + 12f * s, y + rowH - 0.5f, card1.right - 12f * s, y + rowH - 0.5f, palette.Divider, 1f);
            y += rowH;
        }

        string compactVal = settings.Compact switch
        {
            CompactMode.AlwaysCompact => "始终紧凑",
            CompactMode.AlwaysExpanded => "始终展开",
            _ => "自动"
        };
        DrawWinUiComboRow(rt, card1.left, card1.right, ref y, 36f * s, s, "外观模式", compactVal, labelFmt, btnFmt, palette, hoverX, hoverY, FlyoutActionKind.CycleCompactMode, zones);

        string themeVal = settings.Theme switch
        {
            ThemeMode.Dark => "深色",
            ThemeMode.Light => "浅色",
            _ => "跟随系统"
        };
        DrawWinUiComboRow(rt, card1.left, card1.right, ref y, 36f * s, s, "颜色主题", themeVal, labelFmt, btnFmt, palette, hoverX, hoverY, FlyoutActionKind.CycleThemeMode, zones);

        string backdropVal = settings.Backdrop switch
        {
            BackdropMode.Mica => "云母",
            BackdropMode.Solid => "纯色",
            _ => "亚克力"
        };
        DrawWinUiComboRow(rt, card1.left, card1.right, ref y, 36f * s, s, "背景材质", backdropVal, labelFmt, btnFmt, palette, hoverX, hoverY, FlyoutActionKind.CycleBackdropMode, zones, drawDivider: false);

        y += 8f * s;

        // Card 2: Interaction & Behavior SettingsCard group
        var card2 = new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + (4 * 34f * s) };
        DrawWinUiCard(rt, card2, 6f * s, palette);

        DrawWinUiSwitchRow(rt, card2.left, card2.right, ref y, 34f * s, s, "多屏任务栏", settings.ShowOnSecondaryTaskbars, labelFmt, palette, hoverX, hoverY, FlyoutActionKind.ToggleSecondaryTaskbars, zones);
        DrawWinUiSwitchRow(rt, card2.left, card2.right, ref y, 34f * s, s, "悬停详情卡片", settings.EnableHoverTooltip, labelFmt, palette, hoverX, hoverY, FlyoutActionKind.ToggleHoverTooltip, zones);
        DrawWinUiSwitchRow(rt, card2.left, card2.right, ref y, 34f * s, s, "全局热键 (Ctrl+Alt+D)", settings.EnableGlobalHotkey, labelFmt, palette, hoverX, hoverY, FlyoutActionKind.ToggleGlobalHotkey, zones);
        DrawWinUiSwitchRow(rt, card2.left, card2.right, ref y, 34f * s, s, "开机自启动", settings.AutoStartWithWindows, labelFmt, palette, hoverX, hoverY, FlyoutActionKind.ToggleAutoStart, zones, drawDivider: false);

        y += 8f * s;

        // Card 3: WinUI 3 SettingsExpander for Advanced options
        float card3H = 36f * s + (advancedOpen ? 34f * s : 0f);
        var card3 = new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + card3H };
        DrawWinUiCard(rt, card3, 6f * s, palette);

        var advHeader = new D2D_RECT_F { left = card3.left, top = y, right = card3.right, bottom = y + 36f * s };
        if (HitTest(advHeader, hoverX, hoverY))
        {
            D2DRenderContext.FillRoundedRect(rt, new D2D_RECT_F { left = card3.left + 2f, top = advHeader.top + 2f, right = card3.right - 2f, bottom = advHeader.bottom - 2f }, 4f * s, palette.FlyoutRowHoverBg);
        }

        context.DrawText(rt, "高级选项", labelFmt, new D2D_RECT_F { left = card3.left + 12f * s, top = advHeader.top, right = card3.right - 34f * s, bottom = advHeader.bottom }, palette.PrimaryText);
        VectorIcons.Draw(context, rt, advancedOpen ? VectorIconKind.ChevronUp : VectorIconKind.ChevronDown, card3.right - 24f * s, advHeader.top + 12f * s, 12f * s, palette.SecondaryText, s);
        zones.Add(new FlyoutHitZone(advHeader, FlyoutActionKind.ToggleAdvancedSettings));
        y += 36f * s;

        if (advancedOpen)
        {
            D2DRenderContext.DrawLine(rt, card3.left + 12f * s, y, card3.right - 12f * s, y, palette.Divider, 1f);
            DrawWinUiSwitchRow(rt, card3.left, card3.right, ref y, 34f * s, s, "常驻托盘图标", settings.ShowTrayIconFallback, labelFmt, palette, hoverX, hoverY, FlyoutActionKind.ToggleTrayFallback, zones, drawDivider: false);
        }

        y += 10f * s;

        // Data Actions (WinUI 3 StandardButtons)
        float halfW = (widthPx - (pad * 2f) - 8f * s) / 2f;
        var holidayBtn = new D2D_RECT_F { left = pad, top = y, right = pad + halfW, bottom = y + 30f * s };
        DrawIconTextButton(rt, holidayBtn, 4f * s, VectorIconKind.Calendar, $"同步 {BuiltInHolidayPresets.SupportedPresetYear} 节假日", btnFmt, palette, hoverX, hoverY, s);
        zones.Add(new FlyoutHitZone(holidayBtn, FlyoutActionKind.LoadBuiltInHolidays));

        var importBtn = new D2D_RECT_F { left = holidayBtn.right + 8f * s, top = y, right = widthPx - pad, bottom = y + 30f * s };
        DrawIconTextButton(rt, importBtn, 4f * s, VectorIconKind.Import, "导入配置", btnFmt, palette, hoverX, hoverY, s);
        zones.Add(new FlyoutHitZone(importBtn, FlyoutActionKind.ImportBackup));

        var backupBtn = new D2D_RECT_F { left = pad, top = holidayBtn.bottom + 8f * s, right = widthPx - pad, bottom = holidayBtn.bottom + 38f * s };
        DrawIconTextButton(rt, backupBtn, 4f * s, VectorIconKind.Export, "导出备份", btnFmt, palette, hoverX, hoverY, s);
        zones.Add(new FlyoutHitZone(backupBtn, FlyoutActionKind.ExportBackup));

        if (!string.IsNullOrEmpty(statusToast))
        {
            context.DrawText(rt, statusToast, labelFmt, new D2D_RECT_F { left = pad, top = backupBtn.bottom + 4f * s, right = widthPx - pad, bottom = heightPx - 4f * s }, palette.Today);
        }
    }

    private static void DrawWinUiCard(ID2D1RenderTarget* rt, D2D_RECT_F rect, float radius, ThemeColors palette)
    {
        D2DRenderContext.FillRoundedRect(rt, rect, radius, palette.CardBg);
        D2DRenderContext.DrawRoundedRect(rt, rect, radius, palette.CardBorder, 1f);
    }

    private static void DrawWinUiSegmentedTrack(ID2D1RenderTarget* rt, D2D_RECT_F rect, float radius, ThemeColors palette)
    {
        D2DRenderContext.FillRoundedRect(rt, rect, radius, palette.FlyoutChromeBg);
        D2DRenderContext.DrawRoundedRect(rt, rect, radius, palette.CardBorder, 1f);
    }

    private static void DrawWinUiControlBevel(ID2D1RenderTarget* rt, D2D_RECT_F rect, float radius, ThemeColors palette)
    {
        D2DRenderContext.DrawRoundedRect(rt, rect, radius, palette.ControlBorder, 1f);
        D2DRenderContext.DrawLine(rt, rect.left + radius, rect.bottom - 0.5f, rect.right - radius, rect.bottom - 0.5f, palette.ControlBottomBorder, 1f);
    }

    private static void DrawWinUiTextBoxBorder(ID2D1RenderTarget* rt, D2D_RECT_F rect, float radius, bool focused, ThemeColors palette)
    {
        D2DRenderContext.DrawRoundedRect(rt, rect, radius, palette.ControlBorder, 1f);
        if (focused)
        {
            D2DRenderContext.DrawLine(rt, rect.left + 3f, rect.bottom - 1f, rect.right - 3f, rect.bottom - 1f, palette.Accent, 2f);
        }
        else
        {
            D2DRenderContext.DrawLine(rt, rect.left + radius, rect.bottom - 0.5f, rect.right - radius, rect.bottom - 0.5f, palette.ControlBottomBorder, 1f);
        }
    }

    private void DrawWinUiComboRow(
        ID2D1RenderTarget* rt,
        float cardLeft,
        float cardRight,
        ref float y,
        float rowH,
        float s,
        string label,
        string valueText,
        IDWriteTextFormat* labelFmt,
        IDWriteTextFormat* btnFmt,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        FlyoutActionKind action,
        List<FlyoutHitZone> zones,
        bool drawDivider = true)
    {
        var rowRect = new D2D_RECT_F { left = cardLeft, top = y, right = cardRight, bottom = y + rowH };
        context.DrawText(rt, label, labelFmt, new D2D_RECT_F { left = cardLeft + 12f * s, top = y, right = cardRight - 134f * s, bottom = y + rowH }, palette.PrimaryText);

        var pillRect = new D2D_RECT_F { left = cardRight - 12f * s - 108f * s, top = y + 5f * s, right = cardRight - 12f * s, bottom = y + rowH - 5f * s };
        bool hovered = HitTest(rowRect, hoverX, hoverY);
        D2DRenderContext.FillRoundedRect(rt, pillRect, 4f * s, hovered ? palette.ControlHoverBg : palette.ControlSurfaceBg);
        DrawWinUiControlBevel(rt, pillRect, 4f * s, palette);
        context.DrawText(rt, valueText, btnFmt, new D2D_RECT_F { left = pillRect.left + 4f * s, top = pillRect.top, right = pillRect.right - 16f * s, bottom = pillRect.bottom }, palette.PrimaryText);
        VectorIcons.Draw(context, rt, VectorIconKind.ChevronDown, pillRect.right - 15f * s, pillRect.top + ((pillRect.bottom - pillRect.top - 10f * s) / 2f), 10f * s, palette.SecondaryText, s);

        zones.Add(new FlyoutHitZone(rowRect, action));

        if (drawDivider)
        {
            D2DRenderContext.DrawLine(rt, cardLeft + 12f * s, rowRect.bottom - 0.5f, cardRight - 12f * s, rowRect.bottom - 0.5f, palette.Divider, 1f);
        }

        y += rowH;
    }

    private void DrawWinUiSwitchRow(
        ID2D1RenderTarget* rt,
        float cardLeft,
        float cardRight,
        ref float y,
        float rowH,
        float s,
        string label,
        bool isOn,
        IDWriteTextFormat* labelFmt,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        FlyoutActionKind action,
        List<FlyoutHitZone> zones,
        bool drawDivider = true)
    {
        var rowRect = new D2D_RECT_F { left = cardLeft, top = y, right = cardRight, bottom = y + rowH };
        context.DrawText(rt, label, labelFmt, new D2D_RECT_F { left = cardLeft + 12f * s, top = y, right = cardRight - 60f * s, bottom = y + rowH }, palette.PrimaryText);

        DrawWinUiToggleSwitch(rt, cardRight - 12f * s - 40f * s, y + ((rowH - 20f * s) / 2f), s, isOn, palette, HitTest(rowRect, hoverX, hoverY));
        zones.Add(new FlyoutHitZone(rowRect, action));

        if (drawDivider)
        {
            D2DRenderContext.DrawLine(rt, cardLeft + 12f * s, rowRect.bottom - 0.5f, cardRight - 12f * s, rowRect.bottom - 0.5f, palette.Divider, 1f);
        }

        y += rowH;
    }

    private static void DrawWinUiToggleSwitch(
        ID2D1RenderTarget* rt,
        float x,
        float y,
        float s,
        bool isOn,
        ThemeColors palette,
        bool hovered)
    {
        float w = 40f * s;
        float h = 20f * s;
        var track = new D2D_RECT_F { left = x, top = y, right = x + w, bottom = y + h };

        if (isOn)
        {
            D2DRenderContext.FillRoundedRect(rt, track, h / 2f, hovered ? palette.AccentHover : palette.Accent);
        }
        else
        {
            D2DRenderContext.FillRoundedRect(rt, track, h / 2f, hovered ? palette.ControlHoverBg : palette.FlyoutChromeBg);
            D2DRenderContext.DrawRoundedRect(rt, track, h / 2f, palette.SwitchOffStroke, 1f);
        }

        float thumbR = (hovered ? 6.8f : 6.0f) * s;
        float cy = y + (h / 2f);
        float cx = isOn ? (x + w - (10f * s)) : (x + (10f * s));
        D2D1_COLOR_F thumbColor = isOn ? palette.BadgeTextOnAccent : palette.SwitchOffThumb;
        D2DRenderContext.FillEllipse(rt, cx, cy, thumbR, thumbR, thumbColor);
    }

    private void DrawIconTextButton(
        ID2D1RenderTarget* rt,
        D2D_RECT_F rect,
        float radius,
        VectorIconKind icon,
        string text,
        IDWriteTextFormat* fmt,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        float s)
    {
        bool hovered = HitTest(rect, hoverX, hoverY);
        D2DRenderContext.FillRoundedRect(rt, rect, radius, hovered ? palette.ControlHoverBg : palette.ControlSurfaceBg);
        DrawWinUiControlBevel(rt, rect, radius, palette);

        float iconSize = 12.5f * s;
        float gap = 5f * s;
        float textW = context.MeasureTextWidth(text, fmt);
        float totalW = iconSize + gap + textW;
        float startX = rect.left + Math.Max(6f * s, ((rect.right - rect.left) - totalW) / 2f);
        float iconY = rect.top + ((rect.bottom - rect.top - iconSize) / 2f);

        VectorIcons.Draw(context, rt, icon, startX, iconY, iconSize, palette.SecondaryText, s);
        context.DrawText(rt, text, fmt, new D2D_RECT_F { left = startX + iconSize + gap, top = rect.top, right = startX + iconSize + gap + textW + 4f * s, bottom = rect.bottom }, palette.PrimaryText);
    }

    private void DrawUnifiedStepperStrip(
        ID2D1RenderTarget* rt,
        float x,
        float y,
        float width,
        float height,
        float s,
        IDWriteTextFormat* fmt,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        List<FlyoutHitZone> zones,
        ReadOnlySpan<(string Text, FlyoutActionKind Action, float Weight)> segments)
    {
        var full = new D2D_RECT_F { left = x, top = y, right = x + width, bottom = y + height };
        D2DRenderContext.FillRoundedRect(rt, full, 4f * s, palette.ControlSurfaceBg);
        DrawWinUiControlBevel(rt, full, 4f * s, palette);

        float totalWeight = 0f;
        foreach (var seg in segments)
        {
            totalWeight += seg.Weight;
        }

        float curX = x;
        for (int i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            float segW = width * (seg.Weight / totalWeight);
            float btnW = segW < 76f * s ? 17f * s : 21f * s;

            var minusRect = new D2D_RECT_F { left = curX, top = y, right = curX + btnW, bottom = y + height };
            var valRect = new D2D_RECT_F { left = curX + btnW, top = y, right = curX + segW - btnW, bottom = y + height };
            var plusRect = new D2D_RECT_F { left = curX + segW - btnW, top = y, right = curX + segW, bottom = y + height };

            if (HitTest(minusRect, hoverX, hoverY))
            {
                D2DRenderContext.FillRoundedRect(rt, minusRect, 3f * s, palette.FlyoutRowHoverBg);
            }
            else if (HitTest(plusRect, hoverX, hoverY))
            {
                D2DRenderContext.FillRoundedRect(rt, plusRect, 3f * s, palette.FlyoutRowHoverBg);
            }

            if (i > 0)
            {
                D2DRenderContext.DrawLine(rt, curX, y + 5f * s, curX, y + height - 5f * s, palette.Divider, 1f);
            }

            context.DrawText(rt, "−", fmt, minusRect, palette.MutedText);
            context.DrawText(rt, seg.Text, fmt, valRect, palette.PrimaryText, tabularFigures: true);
            context.DrawText(rt, "+", fmt, plusRect, palette.MutedText);

            zones.Add(new FlyoutHitZone(minusRect, seg.Action, IntParam: -1));
            zones.Add(new FlyoutHitZone(valRect, seg.Action, IntParam: 0));
            zones.Add(new FlyoutHitZone(plusRect, seg.Action, IntParam: 1));

            curX += segW;
        }
    }

    private void DrawSoftChip(
        ID2D1RenderTarget* rt,
        D2D_RECT_F rect,
        float radius,
        string text,
        IDWriteTextFormat* fmt,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        bool selected)
    {
        bool hovered = HitTest(rect, hoverX, hoverY);
        D2D1_COLOR_F bg = selected
            ? palette.AccentSoftBg
            : (hovered ? palette.ControlHoverBg : palette.CardBg);
        D2D1_COLOR_F fg = selected ? palette.Accent : palette.PrimaryText;

        D2DRenderContext.FillRoundedRect(rt, rect, radius, bg);
        if (!selected)
        {
            D2DRenderContext.DrawRoundedRect(rt, rect, radius, palette.CardBorder, 1f);
        }

        context.DrawText(rt, text, fmt, rect, fg);
    }

    private void DrawWinUiStandardButton(
        ID2D1RenderTarget* rt,
        D2D_RECT_F rect,
        float radius,
        string text,
        IDWriteTextFormat* fmt,
        ThemeColors palette,
        float hoverX,
        float hoverY)
    {
        bool hovered = HitTest(rect, hoverX, hoverY);
        D2DRenderContext.FillRoundedRect(rt, rect, radius, hovered ? palette.ControlHoverBg : palette.ControlSurfaceBg);
        DrawWinUiControlBevel(rt, rect, radius, palette);
        context.DrawText(rt, text, fmt, rect, palette.PrimaryText);
    }

    private void DrawPrimaryButton(
        ID2D1RenderTarget* rt,
        D2D_RECT_F rect,
        float radius,
        string text,
        IDWriteTextFormat* fmt,
        ThemeColors palette,
        float hoverX,
        float hoverY)
    {
        bool hovered = HitTest(rect, hoverX, hoverY);
        D2D1_COLOR_F bg = hovered ? palette.AccentHover : palette.Accent;
        D2DRenderContext.FillRoundedRect(rt, rect, radius, bg);
        context.DrawText(rt, text, fmt, rect, palette.BadgeTextOnAccent);
    }

    private void DrawGhostTextIconBtn(
        ID2D1RenderTarget* rt,
        D2D_RECT_F rect,
        float radius,
        VectorIconKind icon,
        string text,
        IDWriteTextFormat* fmt,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        float s)
    {
        bool hovered = HitTest(rect, hoverX, hoverY);
        if (hovered)
        {
            D2DRenderContext.FillRoundedRect(rt, rect, radius, palette.FlyoutRowHoverBg);
        }

        float iconSize = 12f * s;
        float iconY = rect.top + (rect.bottom - rect.top - iconSize) / 2f;
        VectorIcons.Draw(context, rt, icon, rect.left + 6f * s, iconY, iconSize, palette.SecondaryText, s);
        context.DrawText(rt, text, fmt, new D2D_RECT_F { left = rect.left + 16f * s, top = rect.top, right = rect.right - 4f * s, bottom = rect.bottom }, palette.PrimaryText);
    }

    private void DrawGhostIconBtn(
        ID2D1RenderTarget* rt,
        D2D_RECT_F rect,
        float radius,
        VectorIconKind icon,
        float iconSize,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        D2D1_COLOR_F fg,
        bool filledAccent = false,
        float strokeScale = 1f)
    {
        if (HitTest(rect, hoverX, hoverY))
        {
            D2DRenderContext.FillRoundedRect(rt, rect, radius, palette.FlyoutRowHoverBg);
        }

        float x = rect.left + (rect.right - rect.left - iconSize) / 2f;
        float y = rect.top + (rect.bottom - rect.top - iconSize) / 2f;
        VectorIcons.Draw(context, rt, icon, x, y, iconSize, fg, strokeScale: strokeScale, filledAccent: filledAccent);
    }

    internal static bool HitTest(D2D_RECT_F rect, float x, float y) =>
        x >= rect.left && x <= rect.right && y >= rect.top && y <= rect.bottom;
}
