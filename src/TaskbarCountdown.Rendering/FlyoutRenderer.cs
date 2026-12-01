using TaskbarCountdown.Core.Calendar;
using TaskbarCountdown.Core.Models;
using Windows.Win32.Graphics.Direct2D;
using Windows.Win32.Graphics.Direct2D.Common;
using Windows.Win32.Graphics.DirectWrite;

namespace TaskbarCountdown.Rendering;

/// <summary>
/// WinUI 3 (Fluent Design System 2) Flyout renderer with translucent ControlFill layers,
/// 8px/4px corner radius hierarchy, WinUI 3 Type Ramp, Pressed/Toggle/FocusVisual states,
/// MenuFlyout dropdowns, and optional FastOutSlowIn motion interpolation.
/// </summary>
internal sealed unsafe class FlyoutRenderer(D2DRenderContext context)
{
    public const int BaseWidthDip = 360;
    public const int MaxHeightDip = 620;
    private const float OverlayRadiusDip = 8f;
    private const float ControlRadiusDip = 4f;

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
        FlyoutInteractionState interaction,
        string? statusToast,
        bool isTitleFocused = false,
        bool advancedSettingsOpen = false,
        ListDragState? dragState = null,
        FlyoutMotionSnapshot? motion = null)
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

            float slidePx = 0f;
            if (motion is { PageProgress: < 0.999f } activeMotion)
            {
                float eased = MotionEasing.FastOutSlowIn(activeMotion.PageProgress);
                slidePx = (1f - eased) * 18f * dpiScale * activeMotion.PageSlideDirection;
                D2D_MATRIX_3X2_F xform = default;
                xform.m11 = 1f;
                xform.m22 = 1f;
                xform.dx = slidePx;
                rt->SetTransform(&xform);
            }

            try
            {
                switch (page)
                {
                    case FlyoutPage.List:
                        RenderListPage(rt, widthPx, heightPx, dpiScale, evaluations, activePinnedId, scrollOffsetPx, settings, palette, interaction, dragState, motion, zones);
                        break;
                    case FlyoutPage.Editor:
                        titleEditBox = RenderEditorPage(rt, widthPx, heightPx, dpiScale, draft, nowLocal, palette, interaction, motion, isTitleFocused, zones);
                        if (titleEditBox is { } editRect && Math.Abs(slidePx) > 0.01f)
                        {
                            titleEditBox = new D2D_RECT_F
                            {
                                left = editRect.left + slidePx,
                                top = editRect.top,
                                right = editRect.right + slidePx,
                                bottom = editRect.bottom
                            };
                        }

                        break;
                    case FlyoutPage.Settings:
                        RenderSettingsPage(rt, widthPx, heightPx, dpiScale, settings, palette, interaction, motion, statusToast, advancedSettingsOpen, zones);
                        break;
                }
            }
            finally
            {
                if (Math.Abs(slidePx) > 0.01f)
                {
                    D2D_MATRIX_3X2_F identity = default;
                    identity.m11 = 1f;
                    identity.m22 = 1f;
                    rt->SetTransform(&identity);
                }
            }

            if (interaction.ShowFocusVisual &&
                interaction.FocusedZoneIndex >= 0 &&
                interaction.FocusedZoneIndex < zones.Count &&
                Math.Abs(slidePx) < 0.5f)
            {
                FlyoutHitZone focused = zones[interaction.FocusedZoneIndex];
                if (focused.IsFocusable)
                {
                    D2DRenderContext.DrawFocusVisual(rt, focused.Bounds, focused.CornerRadius * dpiScale, palette, dpiScale);
                }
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
        FlyoutInteractionState interaction,
        ListDragState? dragState,
        FlyoutMotionSnapshot? motion,
        List<FlyoutHitZone> zones)
    {
        float pad = 16f * s;
        float headerH = 44f * s;
        float footerH = 34f * s;
        float overlayRadius = OverlayRadiusDip * s;
        float controlRadius = ControlRadiusDip * s;
        float hoverX = interaction.HoverX;
        float hoverY = interaction.HoverY;

        IDWriteTextFormat* titleFmt = context.GetOrCreateTextFormat(18f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD, useDisplayFont: true);

        // WinUI 3 Flyout Title Header (Display ramp, no split chrome band)
        context.DrawText(rt, "倒数日", titleFmt, new D2D_RECT_F { left = pad, top = 2f * s, right = widthPx - pad - 68f * s, bottom = headerH }, palette.PrimaryText);

        var cfgBtn = new D2D_RECT_F { left = widthPx - pad - 28f * s, top = 8f * s, right = widthPx - pad, bottom = headerH - 8f * s };
        bool cfgPressed = IsZonePressed(interaction, cfgBtn, FlyoutActionKind.OpenSettings);
        DrawGhostIconBtn(rt, cfgBtn, controlRadius, VectorIconKind.Gear, 14f * s, palette, hoverX, hoverY, palette.SecondaryText, strokeScale: s, isPressed: cfgPressed);
        zones.Add(new FlyoutHitZone(cfgBtn, FlyoutActionKind.OpenSettings, Tooltip: "设置"));

        var newBtn = new D2D_RECT_F { left = cfgBtn.left - 4f * s - 28f * s, top = 8f * s, right = cfgBtn.left - 4f * s, bottom = headerH - 8f * s };
        bool newPressed = IsZonePressed(interaction, newBtn, FlyoutActionKind.OpenNewEditor);
        DrawGhostIconBtn(rt, newBtn, controlRadius, VectorIconKind.Plus, 14f * s, palette, hoverX, hoverY, palette.SecondaryText, strokeScale: s, isPressed: newPressed);
        zones.Add(new FlyoutHitZone(newBtn, FlyoutActionKind.OpenNewEditor, Tooltip: "新建倒数日"));

        // Elevated WinUI 3 Card container for ListView
        float cardTop = headerH + 2f * s;
        float cardBottom = heightPx - footerH - 4f * s;
        var listCard = new D2D_RECT_F { left = pad, top = cardTop, right = widthPx - pad, bottom = cardBottom };
        DrawWinUiCard(rt, listCard, overlayRadius, palette);

        if (evaluations.Count == 0)
        {
            IDWriteTextFormat* emptyFmt = context.GetOrCreateTextFormat(13.5f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_NORMAL, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);
            context.DrawText(rt, "没有日程", emptyFmt, listCard, palette.SecondaryText);
        }
        else
        {
            var (clipTop, clipBottom, rowH) = GetListMetrics(heightPx, s);
            rt->PushAxisAlignedClip(new D2D_RECT_F { left = listCard.left + 1f, top = clipTop, right = listCard.right - 1f, bottom = clipBottom }, D2D1_ANTIALIAS_MODE.D2D1_ANTIALIAS_MODE_PER_PRIMITIVE);
            try
            {
                IDWriteTextFormat* nameFmt = context.GetOrCreateTextFormat(13.5f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_MEDIUM);
                IDWriteTextFormat* metaFmt = context.GetOrCreateTextFormat(12f * s);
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
                        D2DRenderContext.FillRoundedRect(rt, slotRect, controlRadius, palette.AccentSoftBg);
                        D2DRenderContext.DrawRoundedRect(rt, slotRect, controlRadius, FluentThemePalette.WithAlpha(palette.Accent, 0.45f), 1f);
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

                        Guid rowId = GetEventId(evaluations[i]);
                        float extraOffset = 0f;
                        if (motion?.DragRowYOffsets is { } offsets && offsets.TryGetValue(rowId, out float animatedDy))
                        {
                            extraOffset = animatedDy;
                        }

                        float rowY = clipTop - scrollOffsetPx + (visualSlot * rowH) + extraOffset;
                        var rowRect = new D2D_RECT_F { left = listCard.left, top = rowY, right = listCard.right, bottom = rowY + rowH };
                        if (rowRect.bottom >= clipTop && rowRect.top <= clipBottom)
                        {
                            bool drawBottomLine = visualSlot < evaluations.Count - 1 && visualSlot != targetIdx - 1;
                            RenderWinUiListRow(rt, rowRect, s, evaluations[i], activePinnedId, drawBottomLine, palette, interaction, nameFmt, metaFmt, badgeNumFmt, zones, suppressHover: true);
                        }
                    }

                    float floatingTop = Math.Clamp(drag.FloatingTopPx, clipTop - 2f * s, Math.Max(clipTop - 2f * s, clipBottom - rowH + 2f * s));
                    var dragRect = new D2D_RECT_F { left = listCard.left, top = floatingTop, right = listCard.right, bottom = floatingTop + rowH };
                    RenderWinUiListRow(rt, dragRect, s, evaluations[dragFromIdx], activePinnedId, drawBottomLine: false, palette, interaction, nameFmt, metaFmt, badgeNumFmt, zones, suppressHover: true, isDragged: true);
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
                            RenderWinUiListRow(rt, rowRect, s, evaluations[i], activePinnedId, drawBottomLine, palette, interaction, nameFmt, metaFmt, badgeNumFmt, zones);
                        }

                        y += rowH;
                    }
                }

                // WinUI 3 PanningIndicator ScrollBar when scrollable
                float totalContentH = evaluations.Count * rowH;
                float viewportH = clipBottom - clipTop;
                if (totalContentH > viewportH + 1f)
                {
                    float maxScroll = totalContentH - viewportH;
                    float scrollFrac = maxScroll > 0f ? Math.Clamp(scrollOffsetPx / maxScroll, 0f, 1f) : 0f;
                    float thumbH = Math.Max(20f * s, viewportH * (viewportH / totalContentH));
                    float thumbTop = clipTop + ((viewportH - thumbH) * scrollFrac);
                    bool nearScrollbar = hoverX >= listCard.right - (14f * s) && hoverX <= listCard.right && hoverY >= clipTop && hoverY <= clipBottom;
                    float barW = nearScrollbar ? 5f * s : 2.5f * s;
                    var thumbRect = new D2D_RECT_F
                    {
                        left = listCard.right - (3f * s) - barW,
                        top = thumbTop,
                        right = listCard.right - (3f * s),
                        bottom = thumbTop + thumbH
                    };
                    D2DRenderContext.FillRoundedRect(rt, thumbRect, barW / 2f, nearScrollbar ? palette.ScrollThumbHoverBg : palette.ScrollThumbBg);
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
        bool compactPressed = IsZonePressed(interaction, compactBtn, FlyoutActionKind.CycleCompactMode);
        DrawGhostIconBtn(rt, compactBtn, controlRadius, compactIcon, 13.5f * s, palette, hoverX, hoverY, compactColor, strokeScale: s, isPressed: compactPressed);
        zones.Add(new FlyoutHitZone(compactBtn, FlyoutActionKind.CycleCompactMode, Tooltip: compactTooltip));

        var anchorBtn = new D2D_RECT_F { left = compactBtn.left - 4f * s - footBtnSize, top = footBtnTop, right = compactBtn.left - 4f * s, bottom = footBtnTop + footBtnSize };
        var (anchorIcon, anchorTooltip) = settings.Anchor switch
        {
            DockAnchor.TrayLeft => (VectorIconKind.DockTrayLeft, "停靠位置：托盘左侧"),
            DockAnchor.CustomOffset => (VectorIconKind.DockCustomOffset, $"停靠位置：自定义 ({settings.CustomOffsetX}px)"),
            _ => (VectorIconKind.DockLeft, "停靠位置：任务栏左侧")
        };
        bool anchorPressed = IsZonePressed(interaction, anchorBtn, FlyoutActionKind.CycleAnchor);
        DrawGhostIconBtn(rt, anchorBtn, controlRadius, anchorIcon, 13.5f * s, palette, hoverX, hoverY, palette.SecondaryText, strokeScale: s, isPressed: anchorPressed);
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
        FlyoutInteractionState interaction,
        IDWriteTextFormat* nameFmt,
        IDWriteTextFormat* metaFmt,
        IDWriteTextFormat* badgeFmt,
        List<FlyoutHitZone> zones,
        bool suppressHover = false,
        bool isDragged = false)
    {
        float hoverX = interaction.HoverX;
        float hoverY = interaction.HoverY;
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
        bool rowPressed = !suppressHover && IsZonePressed(interaction, row, FlyoutActionKind.SelectPinnedEvent, eventId: item.Id);

        if (isDragged)
        {
            var card = new D2D_RECT_F { left = row.left + 4f * s, top = row.top + 3f * s, right = row.right - 4f * s, bottom = row.bottom - 3f * s };
            D2DRenderContext.FillRoundedRect(rt, card, ControlRadiusDip * s, palette.EditBoxSurfaceBg);
            D2DRenderContext.DrawRoundedRect(rt, card, ControlRadiusDip * s, FluentThemePalette.WithAlpha(palette.Accent, 0.72f), 1.25f);
        }
        else if (rowPressed)
        {
            var highlight = new D2D_RECT_F { left = row.left + 4f * s, top = row.top + 3f * s, right = row.right - 4f * s, bottom = row.bottom - 3f * s };
            D2DRenderContext.FillRoundedRect(rt, highlight, ControlRadiusDip * s, palette.FlyoutRowPressedBg);
        }
        else if (hovered || isActive)
        {
            var highlight = new D2D_RECT_F { left = row.left + 4f * s, top = row.top + 3f * s, right = row.right - 4f * s, bottom = row.bottom - 3f * s };
            D2DRenderContext.FillRoundedRect(rt, highlight, ControlRadiusDip * s, hovered ? palette.FlyoutRowHoverBg : palette.FlyoutRowSelectedBg);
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

        if (drawBottomLine && !hovered && !rowPressed)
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
            D2DRenderContext.FillRoundedRect(rt, badgeRect, ControlRadiusDip * s, statusBg);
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

            bool pinPressed = IsZonePressed(interaction, pinBtn, FlyoutActionKind.TogglePinEvent, eventId: item.Id);
            bool editPressed = IsZonePressed(interaction, editBtn, FlyoutActionKind.EditEvent, eventId: item.Id);
            DrawGhostIconBtn(rt, pinBtn, ControlRadiusDip * s, VectorIconKind.Pin, 12.5f * s, palette, hoverX, hoverY, item.PinnedToTaskbar ? palette.Accent : palette.SecondaryText, item.PinnedToTaskbar, strokeScale: s, isPressed: pinPressed);
            DrawGhostIconBtn(rt, editBtn, ControlRadiusDip * s, VectorIconKind.Pencil, 12.5f * s, palette, hoverX, hoverY, palette.SecondaryText, strokeScale: s, isPressed: editPressed);

            zones.Add(new FlyoutHitZone(pinBtn, FlyoutActionKind.TogglePinEvent, EventId: item.Id, Tooltip: item.PinnedToTaskbar ? "取消置顶" : "置顶到任务栏", IsFocusable: false));
            zones.Add(new FlyoutHitZone(editBtn, FlyoutActionKind.EditEvent, EventId: item.Id, Tooltip: "编辑", IsFocusable: false));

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
        FlyoutInteractionState interaction,
        FlyoutMotionSnapshot? motion,
        bool isTitleFocused,
        List<FlyoutHitZone> zones)
    {
        float pad = 16f * s;
        float headerH = 42f * s;
        float footerH = 50f * s;
        float controlRadius = ControlRadiusDip * s;
        float overlayRadius = OverlayRadiusDip * s;
        float hoverX = interaction.HoverX;
        float hoverY = interaction.HoverY;

        IDWriteTextFormat* headerFmt = context.GetOrCreateTextFormat(18f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD, useDisplayFont: true);
        IDWriteTextFormat* labelFmt = context.GetOrCreateTextFormat(12f * s);
        IDWriteTextFormat* btnFmt = context.GetOrCreateTextFormat(12f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_MEDIUM, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);

        // Seamless WinUI 3 header
        var backBtn = new D2D_RECT_F { left = pad - 4f * s, top = 7f * s, right = pad + 54f * s, bottom = headerH - 7f * s };
        bool backPressed = IsZonePressed(interaction, backBtn, FlyoutActionKind.BackToList);
        DrawGhostTextIconBtn(rt, backBtn, controlRadius, VectorIconKind.ChevronLeft, "返回", btnFmt, palette, hoverX, hoverY, s, isPressed: backPressed);
        zones.Add(new FlyoutHitZone(backBtn, FlyoutActionKind.BackToList));

        string titleText = draft.EditingEventId is null ? "新建倒数日" : "编辑倒数日";
        context.DrawText(rt, titleText, headerFmt, new D2D_RECT_F { left = backBtn.right + 8f * s, top = 0, right = widthPx - pad, bottom = headerH }, palette.PrimaryText);

        float y = headerH + 2f * s;

        // 1. WinUI 3 TextBox (opaque EditBoxSurfaceBg for GDI child + optional Clear button + 2px Accent focus line)
        context.DrawText(rt, "名称", labelFmt, new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + 16f * s }, palette.SecondaryText);
        y += 18f * s;
        var titleBoxFrame = new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + 30f * s };
        D2DRenderContext.FillRoundedRect(rt, titleBoxFrame, controlRadius, palette.EditBoxSurfaceBg);
        DrawWinUiTextBoxBorder(rt, titleBoxFrame, controlRadius, isTitleFocused, palette);
        zones.Add(new FlyoutHitZone(titleBoxFrame, FlyoutActionKind.FocusTitleEdit));

        bool showClearBtn = !string.IsNullOrEmpty(draft.Title) && (isTitleFocused || HitTest(titleBoxFrame, hoverX, hoverY));
        float editRight = titleBoxFrame.right - 9f * s;
        if (showClearBtn)
        {
            var clearBtn = new D2D_RECT_F
            {
                left = titleBoxFrame.right - 27f * s,
                top = titleBoxFrame.top + 3f * s,
                right = titleBoxFrame.right - 3f * s,
                bottom = titleBoxFrame.bottom - 3f * s
            };
            bool clearPressed = IsZonePressed(interaction, clearBtn, FlyoutActionKind.ClearDraftTitle);
            DrawGhostIconBtn(rt, clearBtn, controlRadius, VectorIconKind.Close, 10f * s, palette, hoverX, hoverY, palette.SecondaryText, strokeScale: s, isPressed: clearPressed);
            zones.Add(new FlyoutHitZone(clearBtn, FlyoutActionKind.ClearDraftTitle, Tooltip: "清除"));
            editRight = clearBtn.left - 2f * s;
        }

        var editInnerRect = new D2D_RECT_F { left = titleBoxFrame.left + 9f * s, top = titleBoxFrame.top + 4f * s, right = editRight, bottom = titleBoxFrame.bottom - 4f * s };

        // 2. Monochrome icon selector
        y += 38f * s;
        context.DrawText(rt, "图标", labelFmt, new D2D_RECT_F { left = pad, top = y, right = pad + 42f * s, bottom = y + 26f * s }, palette.SecondaryText);
        float iconStart = pad + 44f * s;
        float iconSlotW = (widthPx - pad - iconStart - (7 * 4f * s)) / 8f;
        VectorIconKind selectedKind = VectorIcons.ResolveEventIcon(draft.IconGlyph);
        for (int i = 0; i < VectorIcons.EventIconChoices.Length; i++)
        {
            var (key, kind, label) = VectorIcons.EventIconChoices[i];
            float x = iconStart + i * (iconSlotW + 4f * s);
            var r = new D2D_RECT_F { left = x, top = y, right = x + iconSlotW, bottom = y + 26f * s };
            bool sel = selectedKind == kind;
            bool iconPressed = IsZonePressed(interaction, r, FlyoutActionKind.SelectGlyph, stringParam: key);
            if (sel)
            {
                D2DRenderContext.FillRoundedRect(rt, r, controlRadius, iconPressed ? palette.FlyoutRowPressedBg : palette.AccentSoftBg);
                float barW = 12f * s;
                D2DRenderContext.FillRoundedRect(rt, new D2D_RECT_F { left = x + (iconSlotW - barW) / 2f, top = r.bottom - 2.5f * s, right = x + (iconSlotW + barW) / 2f, bottom = r.bottom - 0.5f * s }, 1f * s, palette.Accent);
            }
            else if (iconPressed)
            {
                D2DRenderContext.FillRoundedRect(rt, r, controlRadius, palette.FlyoutRowPressedBg);
            }
            else if (HitTest(r, hoverX, hoverY))
            {
                D2DRenderContext.FillRoundedRect(rt, r, controlRadius, palette.FlyoutRowHoverBg);
            }

            float isize = 13.5f * s;
            VectorIcons.Draw(context, rt, kind, x + (iconSlotW - isize) / 2f, y + (26f * s - isize) / 2f - (sel ? 1f * s : 0f), isize, sel ? palette.Accent : palette.SecondaryText, s);
            zones.Add(new FlyoutHitZone(r, FlyoutActionKind.SelectGlyph, StringParam: key, Tooltip: label));
        }

        // 3. Rule Kind WinUI Segmented control
        y += 36f * s;
        context.DrawText(rt, "重复周期", labelFmt, new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + 16f * s }, palette.SecondaryText);
        y += 18f * s;
        var segRect = new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + 28f * s };
        DrawWinUiSegmentedTrack(rt, segRect, controlRadius, palette);
        float tabW = (segRect.right - segRect.left - 4f * s) / 5f;
        for (int i = 0; i < RuleLabels.Length; i++)
        {
            float x = segRect.left + 2f * s + i * tabW;
            var r = new D2D_RECT_F { left = x, top = segRect.top + 2f * s, right = x + tabW, bottom = segRect.bottom - 2f * s };
            bool sel = draft.RuleKindIndex == i;
            bool tabPressed = IsZonePressed(interaction, r, FlyoutActionKind.SelectRuleKind, intParam: i);
            if (sel)
            {
                D2DRenderContext.FillRoundedRect(rt, r, 3.5f * s, tabPressed ? palette.ControlPressedBg : palette.ControlSurfaceBg);
                DrawWinUiControlBevel(rt, r, 3.5f * s, palette, tabPressed);
            }
            else if (tabPressed)
            {
                D2DRenderContext.FillRoundedRect(rt, r, 3.5f * s, palette.FlyoutRowPressedBg);
            }
            else if (HitTest(r, hoverX, hoverY))
            {
                D2DRenderContext.FillRoundedRect(rt, r, 3.5f * s, palette.FlyoutRowHoverBg);
            }

            context.DrawText(rt, RuleLabels[i], btnFmt, r, sel ? palette.PrimaryText : palette.SecondaryText);
            zones.Add(new FlyoutHitZone(r, FlyoutActionKind.SelectRuleKind, IntParam: i, CornerRadius: 3.5f));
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
                bool wdPressed = IsZonePressed(interaction, r, FlyoutActionKind.SelectWeekday, intParam: d);
                DrawToggleChip(rt, r, controlRadius, "周" + WeekdayLabels[d], btnFmt, palette, hoverX, hoverY, sel, wdPressed);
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
                    rt, pad, y, stripW, 26f * s, s, btnFmt, palette, interaction, zones,
                    [
                        ($"{draft.Year}年", FlyoutActionKind.StepYear, 1.12f),
                        ($"{draft.Month}月", FlyoutActionKind.StepMonth, 0.94f),
                        ($"{draft.Day}日", FlyoutActionKind.StepDay, 0.94f)
                    ]);

                var calBtn = new D2D_RECT_F { left = pad + stripW + 6f * s, top = y, right = widthPx - pad, bottom = y + 26f * s };
                bool calPressed = IsZonePressed(interaction, calBtn, FlyoutActionKind.ToggleCalendarPopup);
                DrawToggleChip(rt, calBtn, controlRadius, draft.IsCalendarPopupOpen ? "收起" : "日历", btnFmt, palette, hoverX, hoverY, draft.IsCalendarPopupOpen, calPressed);
                zones.Add(new FlyoutHitZone(calBtn, FlyoutActionKind.ToggleCalendarPopup));
            }
            else if (draft.RuleKindIndex is 1 or 2)
            {
                string mLabel = draft.RuleKindIndex == 2 ? $"农{draft.Month}月" : $"{draft.Month}月";
                string dLabel = draft.RuleKindIndex == 2 && draft.Day <= 10 ? $"初{draft.Day}" : $"{draft.Day}日";
                float leapW = draft.RuleKindIndex == 2 ? 56f * s : 0f;
                float stripW = draft.RuleKindIndex == 2 ? widthPx - (pad * 2) - leapW - 6f * s : 210f * s;

                DrawUnifiedStepperStrip(
                    rt, pad, y, stripW, 26f * s, s, btnFmt, palette, interaction, zones,
                    [
                        (mLabel, FlyoutActionKind.StepMonth, 1.0f),
                        (dLabel, FlyoutActionKind.StepDay, 1.0f)
                    ]);

                if (draft.RuleKindIndex == 2)
                {
                    var leapBtn = new D2D_RECT_F { left = pad + stripW + 6f * s, top = y, right = widthPx - pad, bottom = y + 26f * s };
                    bool leapPressed = IsZonePressed(interaction, leapBtn, FlyoutActionKind.ToggleLeapMonth);
                    DrawToggleChip(rt, leapBtn, controlRadius, "闰月", btnFmt, palette, hoverX, hoverY, draft.IsLeapMonth, leapPressed);
                    zones.Add(new FlyoutHitZone(leapBtn, FlyoutActionKind.ToggleLeapMonth));
                }
            }
            else
            {
                DrawUnifiedStepperStrip(
                    rt, pad, y, 120f * s, 26f * s, s, btnFmt, palette, interaction, zones,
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
                    bool presetPressed = IsZonePressed(interaction, r, FlyoutActionKind.ApplyQuickPresetDays, intParam: presets[i].Days);
                    DrawActionChip(rt, r, controlRadius, presets[i].Label, btnFmt, palette, hoverX, hoverY, presetPressed);
                    zones.Add(new FlyoutHitZone(r, FlyoutActionKind.ApplyQuickPresetDays, IntParam: presets[i].Days));
                }

                y += 28f * s;

                if (draft.IsCalendarPopupOpen)
                {
                    RenderWinUiCalendarView(rt, pad, y, widthPx - (pad * 2), 140f * s, s, overlayRadius, draft, DateOnly.FromDateTime(nowLocal), palette, interaction, btnFmt, zones);
                    y += 146f * s;
                }

                context.DrawText(rt, "时刻", labelFmt, new D2D_RECT_F { left = pad, top = y, right = pad + 32f * s, bottom = y + 24f * s }, palette.SecondaryText);
                float tX = pad + 34f * s;
                DrawUnifiedStepperStrip(
                    rt, tX, y, 134f * s, 24f * s, s, btnFmt, palette, interaction, zones,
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
                    bool qtPressed = IsZonePressed(interaction, qtRect, FlyoutActionKind.ApplyQuickTime, intParam: quickTimes[i].Packed);
                    DrawToggleChip(rt, qtRect, controlRadius, quickTimes[i].Label, btnFmt, palette, hoverX, hoverY, currentHm == quickTimes[i].Packed, qtPressed);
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
        DrawWinUiSegmentedTrack(rt, modeSeg, controlRadius, palette);
        float modeW = (modeSeg.right - modeSeg.left - 4f * s) / 3f;
        for (int i = 0; i < DisplayModeLabels.Length; i++)
        {
            float x = modeSeg.left + 2f * s + i * modeW;
            var r = new D2D_RECT_F { left = x, top = modeSeg.top + 2f * s, right = x + modeW, bottom = modeSeg.bottom - 2f * s };
            bool sel = (int)draft.DisplayMode == i;
            bool modePressed = IsZonePressed(interaction, r, FlyoutActionKind.SelectDisplayMode, intParam: i);
            if (sel)
            {
                D2DRenderContext.FillRoundedRect(rt, r, 3.5f * s, modePressed ? palette.ControlPressedBg : palette.ControlSurfaceBg);
                DrawWinUiControlBevel(rt, r, 3.5f * s, palette, modePressed);
            }
            else if (modePressed)
            {
                D2DRenderContext.FillRoundedRect(rt, r, 3.5f * s, palette.FlyoutRowPressedBg);
            }
            else if (HitTest(r, hoverX, hoverY))
            {
                D2DRenderContext.FillRoundedRect(rt, r, 3.5f * s, palette.FlyoutRowHoverBg);
            }

            context.DrawText(rt, DisplayModeLabels[i], btnFmt, r, sel ? palette.PrimaryText : palette.SecondaryText);
            zones.Add(new FlyoutHitZone(r, FlyoutActionKind.SelectDisplayMode, IntParam: i, CornerRadius: 3.5f));
        }

        // 6. Warning threshold + conditional Overdue behavior
        y += 34f * s;
        context.DrawText(rt, "提前提醒", labelFmt, new D2D_RECT_F { left = pad, top = y, right = pad + 52f * s, bottom = y + 24f * s }, palette.SecondaryText);
        DrawUnifiedStepperStrip(rt, pad + 54f * s, y, 88f * s, 24f * s, s, btnFmt, palette, interaction, zones, [($"{draft.WarningDaysThreshold} 天", FlyoutActionKind.StepWarningDays, 1.0f)]);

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
            bool overduePressed = IsZonePressed(interaction, overdueBtn, FlyoutActionKind.CycleOverdueBehavior);
            DrawToggleChip(rt, overdueBtn, controlRadius, overdueLabel, btnFmt, palette, hoverX, hoverY, draft.OverdueBehavior != OverdueBehavior.ShowElapsedDays, overduePressed);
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

            zones.Add(new FlyoutHitZone(new D2D_RECT_F { left = cx - 10f * s, top = cy - 10f * s, right = cx + 10f * s, bottom = cy + 10f * s }, FlyoutActionKind.SelectAccent, IntParam: (int)AccentOrder[i], CornerRadius: 10f));
        }

        var pinRow = new D2D_RECT_F { left = widthPx - pad - 116f * s, top = y, right = widthPx - pad, bottom = y + 24f * s };
        context.DrawText(rt, "置顶任务栏", labelFmt, new D2D_RECT_F { left = pinRow.left, top = pinRow.top, right = pinRow.right - 44f * s, bottom = pinRow.bottom }, palette.SecondaryText);
        bool pinHover = HitTest(pinRow, hoverX, hoverY);
        bool pinPressed = IsZonePressed(interaction, pinRow, FlyoutActionKind.ToggleDraftPinned);
        float? pinAnim = motion?.ToggleProgress?.TryGetValue(FlyoutActionKind.ToggleDraftPinned, out float pVal) == true ? pVal : null;
        DrawWinUiToggleSwitch(rt, pinRow.right - 40f * s, pinRow.top + 2f * s, s, draft.PinnedToTaskbar, palette, pinHover, pinPressed, pinAnim);
        zones.Add(new FlyoutHitZone(pinRow, FlyoutActionKind.ToggleDraftPinned));

        // Seamless WinUI 3 bottom action bar
        float footTop = heightPx - footerH;
        D2DRenderContext.DrawLine(rt, pad, footTop, widthPx - pad, footTop, palette.Divider, 1f);

        if (draft.EditingEventId is not null)
        {
            var deleteBtn = new D2D_RECT_F { left = pad, top = footTop + 10f * s, right = pad + 54f * s, bottom = heightPx - 10f * s };
            bool deletePressed = IsZonePressed(interaction, deleteBtn, FlyoutActionKind.DeleteDraftEvent);
            if (deletePressed)
            {
                D2DRenderContext.FillRoundedRect(rt, deleteBtn, controlRadius, palette.FlyoutRowPressedBg);
            }
            else if (HitTest(deleteBtn, hoverX, hoverY))
            {
                D2DRenderContext.FillRoundedRect(rt, deleteBtn, controlRadius, palette.OverdueSoftBg);
            }

            context.DrawText(rt, "删除", btnFmt, deleteBtn, palette.Overdue);
            zones.Add(new FlyoutHitZone(deleteBtn, FlyoutActionKind.DeleteDraftEvent));
        }

        var saveBtn = new D2D_RECT_F { left = widthPx - pad - 80f * s, top = footTop + 10f * s, right = widthPx - pad, bottom = heightPx - 10f * s };
        var cancelBtn = new D2D_RECT_F { left = saveBtn.left - 74f * s, top = footTop + 10f * s, right = saveBtn.left - 8f * s, bottom = heightPx - 10f * s };

        bool cancelPressed = IsZonePressed(interaction, cancelBtn, FlyoutActionKind.BackToList);
        bool savePressed = IsZonePressed(interaction, saveBtn, FlyoutActionKind.SaveDraft);
        DrawWinUiStandardButton(rt, cancelBtn, controlRadius, "取消", btnFmt, palette, hoverX, hoverY, cancelPressed);
        DrawPrimaryButton(rt, saveBtn, controlRadius, "保存", btnFmt, palette, hoverX, hoverY, savePressed);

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
        float overlayRadius,
        EventEditorDraft draft,
        DateOnly today,
        ThemeColors palette,
        FlyoutInteractionState interaction,
        IDWriteTextFormat* btnFmt,
        List<FlyoutHitZone> zones)
    {
        float hoverX = interaction.HoverX;
        float hoverY = interaction.HoverY;
        var box = new D2D_RECT_F { left = x, top = y, right = x + width, bottom = y + height };
        DrawWinUiCard(rt, box, overlayRadius, palette);

        int viewYear = Math.Clamp(draft.CalendarViewYear, 1900, 2100);
        int viewMonth = Math.Clamp(draft.CalendarViewMonth, 1, 12);

        float navH = 24f * s;
        var prevBtn = new D2D_RECT_F { left = x + 6f * s, top = y + 3f * s, right = x + 30f * s, bottom = y + navH };
        var nextBtn = new D2D_RECT_F { left = x + width - 30f * s, top = y + 3f * s, right = x + width - 6f * s, bottom = y + navH };
        bool prevPressed = IsZonePressed(interaction, prevBtn, FlyoutActionKind.StepCalendarMonth, intParam: -1);
        bool nextPressed = IsZonePressed(interaction, nextBtn, FlyoutActionKind.StepCalendarMonth, intParam: 1);
        DrawGhostIconBtn(rt, prevBtn, ControlRadiusDip * s, VectorIconKind.ChevronLeft, 11f * s, palette, hoverX, hoverY, palette.SecondaryText, strokeScale: s, isPressed: prevPressed);
        DrawGhostIconBtn(rt, nextBtn, ControlRadiusDip * s, VectorIconKind.ChevronRight, 11f * s, palette, hoverX, hoverY, palette.SecondaryText, strokeScale: s, isPressed: nextPressed);
        zones.Add(new FlyoutHitZone(prevBtn, FlyoutActionKind.StepCalendarMonth, IntParam: -1));
        zones.Add(new FlyoutHitZone(nextBtn, FlyoutActionKind.StepCalendarMonth, IntParam: 1));

        context.DrawText(rt, $"{viewYear}年 {viewMonth}月", btnFmt, new D2D_RECT_F { left = prevBtn.right, top = y + 2f * s, right = nextBtn.left, bottom = y + navH }, palette.PrimaryText);

        float innerX = x + 8f * s;
        float cellW = (width - 16f * s) / 7f;
        float weekY = y + navH;
        IDWriteTextFormat* calFmt = context.GetOrCreateTextFormat(11.5f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_NORMAL, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);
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
            int packedDate = (d.Year * 10000) + (d.Month * 100) + d.Day;
            bool isPressed = IsZonePressed(interaction, cellRect, FlyoutActionKind.PickCalendarDate, intParam: packedDate);

            if (isSelected)
            {
                D2DRenderContext.FillEllipse(rt, cx, cy, circleR, circleR, isPressed ? palette.AccentPressed : palette.Accent);
            }
            else if (isPressed)
            {
                D2DRenderContext.FillEllipse(rt, cx, cy, circleR, circleR, palette.FlyoutRowPressedBg);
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
            zones.Add(new FlyoutHitZone(cellRect, FlyoutActionKind.PickCalendarDate, IntParam: packedDate, IsFocusable: false));
        }
    }

    private void RenderSettingsPage(
        ID2D1RenderTarget* rt,
        int widthPx,
        int heightPx,
        float s,
        TaskbarSettings settings,
        ThemeColors palette,
        FlyoutInteractionState interaction,
        FlyoutMotionSnapshot? motion,
        string? statusToast,
        bool advancedOpen,
        List<FlyoutHitZone> zones)
    {
        float pad = 16f * s;
        float headerH = 42f * s;
        float overlayRadius = OverlayRadiusDip * s;
        float controlRadius = ControlRadiusDip * s;
        FlyoutInteractionState baseInteraction = interaction.OpenComboMenu != ComboMenuTarget.None
            ? interaction with { HoverX = -1f, HoverY = -1f, PressedZone = null }
            : interaction;
        float hoverX = baseInteraction.HoverX;
        float hoverY = baseInteraction.HoverY;

        IDWriteTextFormat* headerFmt = context.GetOrCreateTextFormat(18f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD, useDisplayFont: true);
        IDWriteTextFormat* labelFmt = context.GetOrCreateTextFormat(12.5f * s);
        IDWriteTextFormat* btnFmt = context.GetOrCreateTextFormat(12f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_MEDIUM, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);

        var backBtn = new D2D_RECT_F { left = pad - 4f * s, top = 7f * s, right = pad + 54f * s, bottom = headerH - 7f * s };
        bool backPressed = IsZonePressed(baseInteraction, backBtn, FlyoutActionKind.BackToList);
        DrawGhostTextIconBtn(rt, backBtn, controlRadius, VectorIconKind.ChevronLeft, "返回", btnFmt, palette, hoverX, hoverY, s, isPressed: backPressed);
        zones.Add(new FlyoutHitZone(backBtn, FlyoutActionKind.BackToList));

        context.DrawText(rt, "设置", headerFmt, new D2D_RECT_F { left = backBtn.right + 8f * s, top = 0, right = widthPx - pad, bottom = headerH }, palette.PrimaryText);

        float y = headerH + 2f * s;

        // Card 1: Layout & Appearance SettingsCard group
        float card1H = (4 * 36f * s) + (settings.Anchor == DockAnchor.CustomOffset ? 32f * s : 0f);
        var card1 = new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + card1H };
        DrawWinUiCard(rt, card1, overlayRadius, palette);

        string anchorVal = settings.Anchor switch
        {
            DockAnchor.TrayLeft => "托盘左侧",
            DockAnchor.CustomOffset => $"自定义 ({settings.CustomOffsetX})",
            _ => "任务栏左侧"
        };
        D2D_RECT_F anchorPill = DrawWinUiComboRow(rt, card1.left, card1.right, ref y, 36f * s, s, "停靠位置", anchorVal, labelFmt, btnFmt, palette, baseInteraction, ComboMenuTarget.Anchor, zones);

        if (settings.Anchor == DockAnchor.CustomOffset)
        {
            float rowH = 32f * s;
            context.DrawText(rt, "水平偏移 (px)", labelFmt, new D2D_RECT_F { left = card1.left + 12f * s, top = y, right = card1.right - 140f * s, bottom = y + rowH }, palette.SecondaryText);
            DrawUnifiedStepperStrip(rt, card1.right - 12f * s - 124f * s, y + 4f * s, 124f * s, 24f * s, s, btnFmt, palette, baseInteraction, zones, [($"X: {settings.CustomOffsetX}", FlyoutActionKind.StepCustomOffset, 1.0f)]);
            D2DRenderContext.DrawLine(rt, card1.left + 12f * s, y + rowH - 0.5f, card1.right - 12f * s, y + rowH - 0.5f, palette.Divider, 1f);
            y += rowH;
        }

        string compactVal = settings.Compact switch
        {
            CompactMode.AlwaysCompact => "始终紧凑",
            CompactMode.AlwaysExpanded => "始终展开",
            _ => "自动"
        };
        D2D_RECT_F compactPill = DrawWinUiComboRow(rt, card1.left, card1.right, ref y, 36f * s, s, "外观模式", compactVal, labelFmt, btnFmt, palette, baseInteraction, ComboMenuTarget.Compact, zones);

        string themeVal = settings.Theme switch
        {
            ThemeMode.Dark => "深色",
            ThemeMode.Light => "浅色",
            _ => "跟随系统"
        };
        D2D_RECT_F themePill = DrawWinUiComboRow(rt, card1.left, card1.right, ref y, 36f * s, s, "颜色主题", themeVal, labelFmt, btnFmt, palette, baseInteraction, ComboMenuTarget.Theme, zones);

        string backdropVal = settings.Backdrop switch
        {
            BackdropMode.Mica => "云母",
            BackdropMode.Solid => "纯色",
            _ => "亚克力"
        };
        D2D_RECT_F backdropPill = DrawWinUiComboRow(rt, card1.left, card1.right, ref y, 36f * s, s, "背景材质", backdropVal, labelFmt, btnFmt, palette, baseInteraction, ComboMenuTarget.Backdrop, zones, drawDivider: false);

        y += 8f * s;

        // Card 2: Interaction & Behavior SettingsCard group
        var card2 = new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + (4 * 34f * s) };
        DrawWinUiCard(rt, card2, overlayRadius, palette);

        DrawWinUiSwitchRow(rt, card2.left, card2.right, ref y, 34f * s, s, "多屏任务栏", settings.ShowOnSecondaryTaskbars, labelFmt, palette, baseInteraction, motion, FlyoutActionKind.ToggleSecondaryTaskbars, zones);
        DrawWinUiSwitchRow(rt, card2.left, card2.right, ref y, 34f * s, s, "悬停详情卡片", settings.EnableHoverTooltip, labelFmt, palette, baseInteraction, motion, FlyoutActionKind.ToggleHoverTooltip, zones);
        DrawWinUiSwitchRow(rt, card2.left, card2.right, ref y, 34f * s, s, "全局热键 (Ctrl+Alt+D)", settings.EnableGlobalHotkey, labelFmt, palette, baseInteraction, motion, FlyoutActionKind.ToggleGlobalHotkey, zones);
        DrawWinUiSwitchRow(rt, card2.left, card2.right, ref y, 34f * s, s, "开机自启动", settings.AutoStartWithWindows, labelFmt, palette, baseInteraction, motion, FlyoutActionKind.ToggleAutoStart, zones, drawDivider: false);

        y += 8f * s;

        // Card 3: WinUI 3 SettingsExpander for Advanced options
        float card3H = 36f * s + (advancedOpen ? 34f * s : 0f);
        var card3 = new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + card3H };
        DrawWinUiCard(rt, card3, overlayRadius, palette);

        var advHeader = new D2D_RECT_F { left = card3.left, top = y, right = card3.right, bottom = y + 36f * s };
        bool advPressed = IsZonePressed(baseInteraction, advHeader, FlyoutActionKind.ToggleAdvancedSettings);
        if (advPressed)
        {
            D2DRenderContext.FillRoundedRect(rt, new D2D_RECT_F { left = card3.left + 2f, top = advHeader.top + 2f, right = card3.right - 2f, bottom = advHeader.bottom - 2f }, controlRadius, palette.FlyoutRowPressedBg);
        }
        else if (HitTest(advHeader, hoverX, hoverY))
        {
            D2DRenderContext.FillRoundedRect(rt, new D2D_RECT_F { left = card3.left + 2f, top = advHeader.top + 2f, right = card3.right - 2f, bottom = advHeader.bottom - 2f }, controlRadius, palette.FlyoutRowHoverBg);
        }

        context.DrawText(rt, "高级选项", labelFmt, new D2D_RECT_F { left = card3.left + 12f * s, top = advHeader.top, right = card3.right - 34f * s, bottom = advHeader.bottom }, palette.PrimaryText);
        VectorIcons.Draw(context, rt, advancedOpen ? VectorIconKind.ChevronUp : VectorIconKind.ChevronDown, card3.right - 24f * s, advHeader.top + 12f * s, 12f * s, palette.SecondaryText, s);
        zones.Add(new FlyoutHitZone(advHeader, FlyoutActionKind.ToggleAdvancedSettings));
        y += 36f * s;

        if (advancedOpen)
        {
            D2DRenderContext.DrawLine(rt, card3.left + 12f * s, y, card3.right - 12f * s, y, palette.Divider, 1f);
            DrawWinUiSwitchRow(rt, card3.left, card3.right, ref y, 34f * s, s, "常驻托盘图标", settings.ShowTrayIconFallback, labelFmt, palette, baseInteraction, motion, FlyoutActionKind.ToggleTrayFallback, zones, drawDivider: false);
        }

        y += 10f * s;

        // Data Actions (WinUI 3 StandardButtons)
        float halfW = (widthPx - (pad * 2f) - 8f * s) / 2f;
        var holidayBtn = new D2D_RECT_F { left = pad, top = y, right = pad + halfW, bottom = y + 30f * s };
        bool holidayPressed = IsZonePressed(baseInteraction, holidayBtn, FlyoutActionKind.LoadBuiltInHolidays);
        DrawIconTextButton(rt, holidayBtn, controlRadius, VectorIconKind.Calendar, $"同步 {BuiltInHolidayPresets.SupportedPresetYear} 节假日", btnFmt, palette, hoverX, hoverY, s, holidayPressed);
        zones.Add(new FlyoutHitZone(holidayBtn, FlyoutActionKind.LoadBuiltInHolidays));

        var importBtn = new D2D_RECT_F { left = holidayBtn.right + 8f * s, top = y, right = widthPx - pad, bottom = y + 30f * s };
        bool importPressed = IsZonePressed(baseInteraction, importBtn, FlyoutActionKind.ImportBackup);
        DrawIconTextButton(rt, importBtn, controlRadius, VectorIconKind.Import, "导入配置", btnFmt, palette, hoverX, hoverY, s, importPressed);
        zones.Add(new FlyoutHitZone(importBtn, FlyoutActionKind.ImportBackup));

        var backupBtn = new D2D_RECT_F { left = pad, top = holidayBtn.bottom + 8f * s, right = widthPx - pad, bottom = holidayBtn.bottom + 38f * s };
        bool backupPressed = IsZonePressed(baseInteraction, backupBtn, FlyoutActionKind.ExportBackup);
        DrawIconTextButton(rt, backupBtn, controlRadius, VectorIconKind.Export, "导出备份", btnFmt, palette, hoverX, hoverY, s, backupPressed);
        zones.Add(new FlyoutHitZone(backupBtn, FlyoutActionKind.ExportBackup));

        if (!string.IsNullOrEmpty(statusToast))
        {
            context.DrawText(rt, statusToast, labelFmt, new D2D_RECT_F { left = pad, top = backupBtn.bottom + 4f * s, right = widthPx - pad, bottom = heightPx - 4f * s }, palette.Today);
        }

        if (interaction.OpenComboMenu != ComboMenuTarget.None)
        {
            D2D_RECT_F selectedPill = interaction.OpenComboMenu switch
            {
                ComboMenuTarget.Anchor => anchorPill,
                ComboMenuTarget.Compact => compactPill,
                ComboMenuTarget.Theme => themePill,
                _ => backdropPill
            };

            RenderComboMenuFlyout(rt, widthPx, heightPx, s, overlayRadius, controlRadius, interaction.OpenComboMenu, selectedPill, settings, palette, interaction, labelFmt, zones);
        }
    }

    private void RenderComboMenuFlyout(
        ID2D1RenderTarget* rt,
        int widthPx,
        int heightPx,
        float s,
        float overlayRadius,
        float controlRadius,
        ComboMenuTarget target,
        D2D_RECT_F anchorPill,
        TaskbarSettings settings,
        ThemeColors palette,
        FlyoutInteractionState interaction,
        IDWriteTextFormat* labelFmt,
        List<FlyoutHitZone> zones)
    {
        (FlyoutActionKind Action, int Value, string Label, bool Selected)[] options = target switch
        {
            ComboMenuTarget.Anchor =>
            [
                (FlyoutActionKind.SetAnchor, (int)DockAnchor.TaskbarLeft, "任务栏左侧", settings.Anchor == DockAnchor.TaskbarLeft),
                (FlyoutActionKind.SetAnchor, (int)DockAnchor.TrayLeft, "托盘左侧", settings.Anchor == DockAnchor.TrayLeft),
                (FlyoutActionKind.SetAnchor, (int)DockAnchor.CustomOffset, "自定义偏移", settings.Anchor == DockAnchor.CustomOffset)
            ],
            ComboMenuTarget.Compact =>
            [
                (FlyoutActionKind.SetCompactMode, (int)CompactMode.Auto, "自动", settings.Compact == CompactMode.Auto),
                (FlyoutActionKind.SetCompactMode, (int)CompactMode.AlwaysCompact, "始终紧凑", settings.Compact == CompactMode.AlwaysCompact),
                (FlyoutActionKind.SetCompactMode, (int)CompactMode.AlwaysExpanded, "始终展开", settings.Compact == CompactMode.AlwaysExpanded)
            ],
            ComboMenuTarget.Theme =>
            [
                (FlyoutActionKind.SetThemeMode, (int)ThemeMode.Auto, "跟随系统", settings.Theme == ThemeMode.Auto),
                (FlyoutActionKind.SetThemeMode, (int)ThemeMode.Dark, "深色", settings.Theme == ThemeMode.Dark),
                (FlyoutActionKind.SetThemeMode, (int)ThemeMode.Light, "浅色", settings.Theme == ThemeMode.Light)
            ],
            _ =>
            [
                (FlyoutActionKind.SetBackdropMode, (int)BackdropMode.Mica, "云母 (Mica)", settings.Backdrop == BackdropMode.Mica),
                (FlyoutActionKind.SetBackdropMode, (int)BackdropMode.Acrylic, "亚克力 (Acrylic)", settings.Backdrop == BackdropMode.Acrylic),
                (FlyoutActionKind.SetBackdropMode, (int)BackdropMode.Solid, "纯色", settings.Backdrop == BackdropMode.Solid)
            ]
        };

        float menuW = Math.Max(anchorPill.right - anchorPill.left, 138f * s);
        float menuRight = Math.Min(widthPx - (12f * s), anchorPill.right);
        float menuLeft = Math.Max(12f * s, menuRight - menuW);
        float itemH = 30f * s;
        float pad = 4f * s;
        float menuH = (options.Length * itemH) + (pad * 2f);
        float menuTop = anchorPill.bottom + (4f * s);
        if (menuTop + menuH > heightPx - (8f * s))
        {
            menuTop = Math.Max(8f * s, anchorPill.top - menuH - (4f * s));
        }

        var menuRect = new D2D_RECT_F { left = menuLeft, top = menuTop, right = menuRight, bottom = menuTop + menuH };
        D2DRenderContext.DrawDropShadow(rt, menuRect, overlayRadius, s, palette.TooltipShadow);
        D2DRenderContext.FillRoundedRect(rt, menuRect, overlayRadius, palette.FlyoutSurfaceBg);
        D2DRenderContext.DrawRoundedRect(rt, menuRect, overlayRadius, palette.FlyoutBorder, 1f);

        zones.Clear();
        for (int i = 0; i < options.Length; i++)
        {
            var opt = options[i];
            var itemRect = new D2D_RECT_F
            {
                left = menuLeft + pad,
                top = menuTop + pad + (i * itemH),
                right = menuRight - pad,
                bottom = menuTop + pad + ((i + 1) * itemH)
            };

            bool hovered = HitTest(itemRect, interaction.HoverX, interaction.HoverY);
            bool pressed = IsZonePressed(interaction, itemRect, opt.Action, intParam: opt.Value);
            if (pressed)
            {
                D2DRenderContext.FillRoundedRect(rt, itemRect, controlRadius, palette.FlyoutRowPressedBg);
            }
            else if (hovered || opt.Selected)
            {
                D2DRenderContext.FillRoundedRect(rt, itemRect, controlRadius, hovered ? palette.FlyoutRowHoverBg : palette.FlyoutRowSelectedBg);
            }

            if (opt.Selected)
            {
                var pill = new D2D_RECT_F
                {
                    left = itemRect.left + (2f * s),
                    top = itemRect.top + ((itemH - (16f * s)) / 2f),
                    right = itemRect.left + (5f * s),
                    bottom = itemRect.top + ((itemH + (16f * s)) / 2f)
                };
                D2DRenderContext.FillRoundedRect(rt, pill, 1.5f * s, palette.Accent);
            }

            context.DrawText(rt, opt.Label, labelFmt, new D2D_RECT_F { left = itemRect.left + (12f * s), top = itemRect.top, right = itemRect.right - (8f * s), bottom = itemRect.bottom }, palette.PrimaryText);
            zones.Add(new FlyoutHitZone(itemRect, opt.Action, IntParam: opt.Value));
        }

        zones.Add(new FlyoutHitZone(new D2D_RECT_F { left = 0, top = 0, right = widthPx, bottom = heightPx }, FlyoutActionKind.CloseComboMenu, IsFocusable: false));
    }

    private static bool IsZonePressed(
        FlyoutInteractionState interaction,
        D2D_RECT_F rect,
        FlyoutActionKind action,
        int intParam = 0,
        Guid eventId = default,
        string? stringParam = null) =>
        interaction.PressedZone is { } pz &&
        pz.Action == action &&
        pz.IntParam == intParam &&
        pz.EventId == eventId &&
        string.Equals(pz.StringParam, stringParam, StringComparison.Ordinal) &&
        HitTest(rect, interaction.HoverX, interaction.HoverY);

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

    private static void DrawWinUiControlBevel(ID2D1RenderTarget* rt, D2D_RECT_F rect, float radius, ThemeColors palette, bool isPressed = false)
    {
        D2DRenderContext.DrawRoundedRect(rt, rect, radius, palette.ControlBorder, 1f);
        if (!isPressed && !palette.IsHighContrast)
        {
            D2DRenderContext.DrawLine(rt, rect.left + radius, rect.top + 0.5f, rect.right - radius, rect.top + 0.5f, palette.ControlElevationTopBorder, 1f);
            D2DRenderContext.DrawLine(rt, rect.left + radius, rect.bottom - 0.5f, rect.right - radius, rect.bottom - 0.5f, palette.ControlBottomBorder, 1f);
        }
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

    private D2D_RECT_F DrawWinUiComboRow(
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
        FlyoutInteractionState interaction,
        ComboMenuTarget target,
        List<FlyoutHitZone> zones,
        bool drawDivider = true)
    {
        var rowRect = new D2D_RECT_F { left = cardLeft, top = y, right = cardRight, bottom = y + rowH };
        context.DrawText(rt, label, labelFmt, new D2D_RECT_F { left = cardLeft + 12f * s, top = y, right = cardRight - 134f * s, bottom = y + rowH }, palette.PrimaryText);

        var pillRect = new D2D_RECT_F { left = cardRight - 12f * s - 108f * s, top = y + 5f * s, right = cardRight - 12f * s, bottom = y + rowH - 5f * s };
        bool hovered = HitTest(rowRect, interaction.HoverX, interaction.HoverY);
        bool pressed = IsZonePressed(interaction, rowRect, FlyoutActionKind.OpenComboMenu, intParam: (int)target);
        D2D1_COLOR_F bg = pressed ? palette.ControlPressedBg : (hovered ? palette.ControlHoverBg : palette.ControlSurfaceBg);
        D2DRenderContext.FillRoundedRect(rt, pillRect, ControlRadiusDip * s, bg);
        DrawWinUiControlBevel(rt, pillRect, ControlRadiusDip * s, palette, pressed);
        context.DrawText(rt, valueText, btnFmt, new D2D_RECT_F { left = pillRect.left + 4f * s, top = pillRect.top, right = pillRect.right - 16f * s, bottom = pillRect.bottom }, palette.PrimaryText);
        VectorIcons.Draw(context, rt, VectorIconKind.ChevronDown, pillRect.right - 15f * s, pillRect.top + ((pillRect.bottom - pillRect.top - 10f * s) / 2f), 10f * s, palette.SecondaryText, s);

        zones.Add(new FlyoutHitZone(rowRect, FlyoutActionKind.OpenComboMenu, IntParam: (int)target));

        if (drawDivider)
        {
            D2DRenderContext.DrawLine(rt, cardLeft + 12f * s, rowRect.bottom - 0.5f, cardRight - 12f * s, rowRect.bottom - 0.5f, palette.Divider, 1f);
        }

        y += rowH;
        return pillRect;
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
        FlyoutInteractionState interaction,
        FlyoutMotionSnapshot? motion,
        FlyoutActionKind action,
        List<FlyoutHitZone> zones,
        bool drawDivider = true)
    {
        var rowRect = new D2D_RECT_F { left = cardLeft, top = y, right = cardRight, bottom = y + rowH };
        context.DrawText(rt, label, labelFmt, new D2D_RECT_F { left = cardLeft + 12f * s, top = y, right = cardRight - 60f * s, bottom = y + rowH }, palette.PrimaryText);

        bool hovered = HitTest(rowRect, interaction.HoverX, interaction.HoverY);
        bool pressed = IsZonePressed(interaction, rowRect, action);
        float? animPos = motion?.ToggleProgress?.TryGetValue(action, out float val) == true ? val : null;
        DrawWinUiToggleSwitch(rt, cardRight - 12f * s - 40f * s, y + ((rowH - 20f * s) / 2f), s, isOn, palette, hovered, pressed, animPos);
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
        bool hovered,
        bool pressed = false,
        float? animatedProgress = null)
    {
        float w = 40f * s;
        float h = 20f * s;
        float thumbPos = Math.Clamp(animatedProgress ?? (isOn ? 1f : 0f), 0f, 1f);
        var track = new D2D_RECT_F { left = x, top = y, right = x + w, bottom = y + h };

        D2D1_COLOR_F offBg = pressed ? palette.ControlPressedBg : (hovered ? palette.ControlHoverBg : palette.FlyoutChromeBg);
        D2D1_COLOR_F onBg = pressed ? palette.AccentPressed : (hovered ? palette.AccentHover : palette.Accent);
        D2D1_COLOR_F trackBg = FluentThemePalette.Lerp(offBg, onBg, thumbPos);
        D2DRenderContext.FillRoundedRect(rt, track, h / 2f, trackBg);

        if (thumbPos < 0.99f)
        {
            D2D1_COLOR_F stroke = FluentThemePalette.WithAlpha(palette.SwitchOffStroke, palette.SwitchOffStroke.a * (1f - thumbPos));
            D2DRenderContext.DrawRoundedRect(rt, track, h / 2f, stroke, 1f);
        }

        float ry = (hovered || pressed ? 6.6f : 6.0f) * s;
        float rx = pressed ? 8.8f * s : ry;
        float cy = y + (h / 2f);
        float cx = MotionEasing.Lerp(x + (10f * s), x + w - (10f * s), thumbPos);
        float leftEdge = Math.Clamp(cx - rx, x + (3f * s), x + w - (3f * s) - (rx * 2f));
        var thumbRect = new D2D_RECT_F { left = leftEdge, top = cy - ry, right = leftEdge + (rx * 2f), bottom = cy + ry };
        D2D1_COLOR_F thumbColor = FluentThemePalette.Lerp(palette.SwitchOffThumb, palette.BadgeTextOnAccent, thumbPos);
        D2DRenderContext.FillRoundedRect(rt, thumbRect, ry, thumbColor);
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
        float s,
        bool isPressed = false)
    {
        bool hovered = HitTest(rect, hoverX, hoverY);
        D2D1_COLOR_F bg = isPressed ? palette.ControlPressedBg : (hovered ? palette.ControlHoverBg : palette.ControlSurfaceBg);
        D2DRenderContext.FillRoundedRect(rt, rect, radius, bg);
        DrawWinUiControlBevel(rt, rect, radius, palette, isPressed);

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
        FlyoutInteractionState interaction,
        List<FlyoutHitZone> zones,
        ReadOnlySpan<(string Text, FlyoutActionKind Action, float Weight)> segments)
    {
        float hoverX = interaction.HoverX;
        float hoverY = interaction.HoverY;
        var full = new D2D_RECT_F { left = x, top = y, right = x + width, bottom = y + height };
        D2DRenderContext.FillRoundedRect(rt, full, ControlRadiusDip * s, palette.ControlSurfaceBg);
        DrawWinUiControlBevel(rt, full, ControlRadiusDip * s, palette);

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

            bool minusPressed = IsZonePressed(interaction, minusRect, seg.Action, intParam: -1);
            bool plusPressed = IsZonePressed(interaction, plusRect, seg.Action, intParam: 1);

            if (minusPressed)
            {
                D2DRenderContext.FillRoundedRect(rt, minusRect, 3f * s, palette.FlyoutRowPressedBg);
            }
            else if (HitTest(minusRect, hoverX, hoverY))
            {
                D2DRenderContext.FillRoundedRect(rt, minusRect, 3f * s, palette.FlyoutRowHoverBg);
            }

            if (plusPressed)
            {
                D2DRenderContext.FillRoundedRect(rt, plusRect, 3f * s, palette.FlyoutRowPressedBg);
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

            zones.Add(new FlyoutHitZone(minusRect, seg.Action, IntParam: -1, CornerRadius: 3f));
            zones.Add(new FlyoutHitZone(valRect, seg.Action, IntParam: 0, IsFocusable: false));
            zones.Add(new FlyoutHitZone(plusRect, seg.Action, IntParam: 1, CornerRadius: 3f));

            curX += segW;
        }
    }

    private void DrawToggleChip(
        ID2D1RenderTarget* rt,
        D2D_RECT_F rect,
        float radius,
        string text,
        IDWriteTextFormat* fmt,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        bool selected,
        bool isPressed = false)
    {
        bool hovered = HitTest(rect, hoverX, hoverY);
        if (selected)
        {
            D2D1_COLOR_F bg = isPressed ? palette.AccentPressed : (hovered ? palette.AccentHover : palette.Accent);
            D2DRenderContext.FillRoundedRect(rt, rect, radius, bg);
            context.DrawText(rt, text, fmt, rect, palette.BadgeTextOnAccent);
            return;
        }

        DrawActionChip(rt, rect, radius, text, fmt, palette, hoverX, hoverY, isPressed);
    }

    private void DrawActionChip(
        ID2D1RenderTarget* rt,
        D2D_RECT_F rect,
        float radius,
        string text,
        IDWriteTextFormat* fmt,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        bool isPressed = false)
    {
        bool hovered = HitTest(rect, hoverX, hoverY);
        D2D1_COLOR_F bg = isPressed ? palette.ControlPressedBg : (hovered ? palette.ControlHoverBg : palette.ControlSurfaceBg);
        D2DRenderContext.FillRoundedRect(rt, rect, radius, bg);
        DrawWinUiControlBevel(rt, rect, radius, palette, isPressed);
        context.DrawText(rt, text, fmt, rect, palette.PrimaryText);
    }

    private void DrawWinUiStandardButton(
        ID2D1RenderTarget* rt,
        D2D_RECT_F rect,
        float radius,
        string text,
        IDWriteTextFormat* fmt,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        bool isPressed = false)
    {
        bool hovered = HitTest(rect, hoverX, hoverY);
        D2D1_COLOR_F bg = isPressed ? palette.ControlPressedBg : (hovered ? palette.ControlHoverBg : palette.ControlSurfaceBg);
        D2DRenderContext.FillRoundedRect(rt, rect, radius, bg);
        DrawWinUiControlBevel(rt, rect, radius, palette, isPressed);
        context.DrawText(rt, text, fmt, rect, isPressed ? palette.SecondaryText : palette.PrimaryText);
    }

    private void DrawPrimaryButton(
        ID2D1RenderTarget* rt,
        D2D_RECT_F rect,
        float radius,
        string text,
        IDWriteTextFormat* fmt,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        bool isPressed = false)
    {
        bool hovered = HitTest(rect, hoverX, hoverY);
        D2D1_COLOR_F bg = isPressed ? palette.AccentPressed : (hovered ? palette.AccentHover : palette.Accent);
        D2DRenderContext.FillRoundedRect(rt, rect, radius, bg);
        D2D1_COLOR_F fg = isPressed ? FluentThemePalette.WithAlpha(palette.BadgeTextOnAccent, 0.72f) : palette.BadgeTextOnAccent;
        context.DrawText(rt, text, fmt, rect, fg);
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
        float s,
        bool isPressed = false)
    {
        bool hovered = HitTest(rect, hoverX, hoverY);
        if (isPressed)
        {
            D2DRenderContext.FillRoundedRect(rt, rect, radius, palette.FlyoutRowPressedBg);
        }
        else if (hovered)
        {
            D2DRenderContext.FillRoundedRect(rt, rect, radius, palette.FlyoutRowHoverBg);
        }

        float iconSize = 12f * s;
        float iconY = rect.top + (rect.bottom - rect.top - iconSize) / 2f;
        VectorIcons.Draw(context, rt, icon, rect.left + 6f * s, iconY, iconSize, palette.SecondaryText, s);
        context.DrawText(rt, text, fmt, new D2D_RECT_F { left = rect.left + 16f * s, top = rect.top, right = rect.right - 4f * s, bottom = rect.bottom }, isPressed ? palette.SecondaryText : palette.PrimaryText);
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
        float strokeScale = 1f,
        bool isPressed = false)
    {
        if (isPressed)
        {
            D2DRenderContext.FillRoundedRect(rt, rect, radius, palette.FlyoutRowPressedBg);
        }
        else if (HitTest(rect, hoverX, hoverY))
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
