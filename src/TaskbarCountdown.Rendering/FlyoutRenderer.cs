using TaskbarCountdown.Core.Calendar;
using TaskbarCountdown.Core.Models;
using Windows.Win32.Graphics.Direct2D;
using Windows.Win32.Graphics.Direct2D.Common;
using Windows.Win32.Graphics.DirectWrite;

namespace TaskbarCountdown.Rendering;

/// <summary>
/// Precision Flat Utility Flyout modeled after dbx desktop style:
/// clean white/slate chrome, 1px hairline dividers, compact flat rows, and hover-revealed line actions.
/// </summary>
internal sealed unsafe class FlyoutRenderer(D2DRenderContext context)
{
    public const int BaseWidthDip = 360;
    public const int MaxHeightDip = 610;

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
        bool isCalendarOpen = false,
        bool hasCustomOffset = false)
    {
        float dipHeight = page switch
        {
            FlyoutPage.List => 42f + Math.Clamp(Math.Max(1, eventCount), 1, 6) * 48f + 32f,
            FlyoutPage.Editor => isCalendarOpen ? 588f : 456f,
            FlyoutPage.Settings => hasCustomOffset ? 464f : 436f,
            _ => 320f
        };

        return (int)Math.Ceiling(Math.Min(dipHeight, MaxHeightDip) * dpiScale);
    }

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
        string? statusToast)
    {
        ID2D1RenderTarget* rt = (ID2D1RenderTarget*)hwndRt;
        List<FlyoutHitZone> zones = [];
        D2D_RECT_F? titleEditBox = null;

        hwndRt->BeginDraw();
        try
        {
            // Solid crisp dbx surface + 1px border (Win11 DWM clips native rounded corners)
            var fullRect = new D2D_RECT_F { left = 0, top = 0, right = widthPx, bottom = heightPx };
            D2DRenderContext.FillRect(rt, fullRect, palette.FlyoutSurfaceBg);

            switch (page)
            {
                case FlyoutPage.List:
                    RenderListPage(rt, widthPx, heightPx, dpiScale, evaluations, activePinnedId, scrollOffsetPx, settings, nowLocal, palette, hoverX, hoverY, zones);
                    break;
                case FlyoutPage.Editor:
                    titleEditBox = RenderEditorPage(rt, widthPx, heightPx, dpiScale, draft, nowLocal, palette, hoverX, hoverY, zones);
                    break;
                case FlyoutPage.Settings:
                    RenderSettingsPage(rt, widthPx, heightPx, dpiScale, settings, palette, hoverX, hoverY, statusToast, zones);
                    break;
            }

            D2DRenderContext.DrawRoundedRect(
                rt,
                new D2D_RECT_F { left = 0.5f, top = 0.5f, right = widthPx - 0.5f, bottom = heightPx - 0.5f },
                8f * dpiScale,
                palette.FlyoutBorder,
                1f);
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
        DateTime nowLocal,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        List<FlyoutHitZone> zones)
    {
        float pad = 12f * s;
        float headerH = 40f * s;
        float footerH = 30f * s;

        // Top dbx chrome toolbar
        D2DRenderContext.FillRect(rt, new D2D_RECT_F { left = 0, top = 0, right = widthPx, bottom = headerH }, palette.FlyoutChromeBg);
        D2DRenderContext.DrawLine(rt, 0, headerH, widthPx, headerH, palette.Divider, 1f);

        IDWriteTextFormat* titleFmt = context.GetOrCreateTextFormat(13f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD);
        IDWriteTextFormat* subFmt = context.GetOrCreateTextFormat(11.5f * s);
        IDWriteTextFormat* btnFmt = context.GetOrCreateTextFormat(12f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_MEDIUM, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);

        VectorIcons.Draw(context, rt, VectorIconKind.Calendar, pad, (headerH - 14f * s) / 2f, 14f * s, palette.PrimaryText, s);
        context.DrawText(rt, "倒数日", titleFmt, new D2D_RECT_F { left = pad + 19f * s, top = 0, right = pad + 64f * s, bottom = headerH }, palette.PrimaryText);

        // Subtle vertical breadcrumb divider + today's Solar/Lunar date
        float sepX = pad + 66f * s;
        D2DRenderContext.DrawLine(rt, sepX, 12f * s, sepX, headerH - 12f * s, palette.Divider, 1f);
        context.DrawText(rt, FormatTodayHeader(nowLocal), subFmt, new D2D_RECT_F { left = sepX + 8f * s, top = 0, right = widthPx - 96f * s, bottom = headerH }, palette.SecondaryText);

        // Ghost toolbar buttons: [+ 新建] and [⚙]
        var cfgBtn = new D2D_RECT_F { left = widthPx - pad - 26f * s, top = 7f * s, right = widthPx - pad, bottom = headerH - 7f * s };
        DrawGhostIconBtn(rt, cfgBtn, 4f * s, VectorIconKind.Gear, 13.5f * s, palette, hoverX, hoverY, palette.SecondaryText);
        zones.Add(new FlyoutHitZone(cfgBtn, FlyoutActionKind.OpenSettings));

        var newBtn = new D2D_RECT_F { left = cfgBtn.left - 62f * s, top = 7f * s, right = cfgBtn.left - 4f * s, bottom = headerH - 7f * s };
        DrawGhostTextIconBtn(rt, newBtn, 4f * s, VectorIconKind.Plus, "新建", btnFmt, palette, hoverX, hoverY, s);
        zones.Add(new FlyoutHitZone(newBtn, FlyoutActionKind.OpenNewEditor));

        // Flat table-style rows
        float listTop = headerH;
        float listBottom = heightPx - footerH;

        if (evaluations.Count == 0)
        {
            IDWriteTextFormat* emptyFmt = context.GetOrCreateTextFormat(12.5f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_NORMAL, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);
            context.DrawText(rt, "暂无倒数日记录，点击右上角「+ 新建」", emptyFmt, new D2D_RECT_F { left = pad, top = listTop, right = widthPx - pad, bottom = listBottom }, palette.SecondaryText);
        }
        else
        {
            rt->PushAxisAlignedClip(new D2D_RECT_F { left = 0, top = listTop, right = widthPx, bottom = listBottom }, D2D1_ANTIALIAS_MODE.D2D1_ANTIALIAS_MODE_PER_PRIMITIVE);
            try
            {
                float rowH = 48f * s;
                float y = listTop - scrollOffsetPx;

                IDWriteTextFormat* nameFmt = context.GetOrCreateTextFormat(13f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_MEDIUM);
                IDWriteTextFormat* metaFmt = context.GetOrCreateTextFormat(11f * s);
                IDWriteTextFormat* badgeNumFmt = context.GetOrCreateTextFormat(12f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);

                for (int i = 0; i < evaluations.Count; i++)
                {
                    var rowRect = new D2D_RECT_F { left = 0, top = y, right = widthPx, bottom = y + rowH };
                    if (rowRect.bottom >= listTop && rowRect.top <= listBottom)
                    {
                        bool drawBottomLine = i < evaluations.Count - 1;
                        RenderFlatEventRow(rt, rowRect, s, pad, evaluations[i], i, evaluations.Count, activePinnedId, drawBottomLine, palette, hoverX, hoverY, nameFmt, metaFmt, badgeNumFmt, zones);
                    }

                    y += rowH;
                }
            }
            finally
            {
                rt->PopAxisAlignedClip();
            }
        }

        // Bottom dbx status bar
        float footTop = heightPx - footerH;
        D2DRenderContext.FillRect(rt, new D2D_RECT_F { left = 0, top = footTop, right = widthPx, bottom = heightPx }, palette.FlyoutChromeBg);
        D2DRenderContext.DrawLine(rt, 0, footTop, widthPx, footTop, palette.Divider, 1f);

        IDWriteTextFormat* footFmt = context.GetOrCreateTextFormat(11f * s);
        IDWriteTextFormat* chipFmt = context.GetOrCreateTextFormat(11f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_MEDIUM, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);
        context.DrawText(rt, $"共 {evaluations.Count} 项 · 滚轮切换", footFmt, new D2D_RECT_F { left = pad, top = footTop, right = widthPx - 120f * s, bottom = heightPx }, palette.SecondaryText);

        string compactTxt = settings.Compact == CompactMode.AlwaysCompact ? "紧凑" : "展开";
        var compactChip = new D2D_RECT_F { left = widthPx - pad - 40f * s, top = footTop + 5f * s, right = widthPx - pad, bottom = heightPx - 5f * s };
        DrawStatusChip(rt, compactChip, 3.5f * s, compactTxt, chipFmt, palette, hoverX, hoverY, settings.Compact == CompactMode.AlwaysCompact);
        zones.Add(new FlyoutHitZone(compactChip, FlyoutActionKind.CycleCompactMode));

        string anchorTxt = settings.Anchor switch
        {
            DockAnchor.TrayLeft => "托盘侧",
            DockAnchor.CustomOffset => "自定义",
            _ => "最左侧"
        };
        var anchorChip = new D2D_RECT_F { left = compactChip.left - 54f * s, top = footTop + 5f * s, right = compactChip.left - 4f * s, bottom = heightPx - 5f * s };
        DrawStatusChip(rt, anchorChip, 3.5f * s, anchorTxt, chipFmt, palette, hoverX, hoverY, false);
        zones.Add(new FlyoutHitZone(anchorChip, FlyoutActionKind.CycleAnchor));
    }

    private void RenderFlatEventRow(
        ID2D1RenderTarget* rt,
        D2D_RECT_F row,
        float s,
        float pad,
        CountdownEvaluation eval,
        int index,
        int totalCount,
        Guid? activePinnedId,
        bool drawBottomLine,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        IDWriteTextFormat* nameFmt,
        IDWriteTextFormat* metaFmt,
        IDWriteTextFormat* badgeFmt,
        List<FlyoutHitZone> zones)
    {
        bool hovered = HitTest(row, hoverX, hoverY);
        var (iconKind, title, numText, unitText, statusFg, statusBg, _) = TaskbarWidgetRenderer.ExtractDisplayParts(eval, palette);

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

        if (hovered || isActive)
        {
            var highlight = new D2D_RECT_F { left = 6f * s, top = row.top + 2f * s, right = row.right - 6f * s, bottom = row.bottom - 2f * s };
            D2DRenderContext.FillRoundedRect(rt, highlight, 4f * s, hovered ? palette.FlyoutRowHoverBg : palette.FlyoutRowSelectedBg);
        }

        if (drawBottomLine && !hovered)
        {
            D2DRenderContext.DrawLine(rt, pad, row.bottom - 0.5f, row.right - pad, row.bottom - 0.5f, palette.Divider, 1f);
        }

        // Left icon + tiny semantic dot if custom accent
        float iconSize = 14f * s;
        float iconTop = row.top + (row.bottom - row.top - iconSize) / 2f;
        D2D1_COLOR_F iconColor = item.Accent == AccentPreset.System
            ? (isActive ? palette.Accent : palette.SecondaryText)
            : FluentThemePalette.ResolveEventDotColor(item.Accent, palette);
        VectorIcons.Draw(context, rt, iconKind, pad, iconTop, iconSize, iconColor, s);

        // Right-aligned status badge ("79 天" / "今天" / "+3 天")
        string badgeFull = string.IsNullOrEmpty(unitText) ? numText : $"{numText} {unitText}";
        float badgeW = Math.Max(46f * s, context.MeasureTextWidth(badgeFull, badgeFmt) + 14f * s);
        float rightEdge = row.right - pad;
        float badgeH = 22f * s;
        float badgeTop = row.top + (row.bottom - row.top - badgeH) / 2f;
        var badgeRect = new D2D_RECT_F { left = rightEdge - badgeW, top = badgeTop, right = rightEdge, bottom = badgeTop + badgeH };
        D2DRenderContext.FillRoundedRect(rt, badgeRect, 4f * s, statusBg);
        context.DrawText(rt, badgeFull, badgeFmt, badgeRect, statusFg);

        float textRight = badgeRect.left - 8f * s;

        // Action ghost icons appear smoothly on row hover (zero clutter at rest)
        if (hovered)
        {
            float actSize = 20f * s;
            float gap = 2f * s;
            float actTop = row.top + (row.bottom - row.top - actSize) / 2f;
            var delBtn = new D2D_RECT_F { left = badgeRect.left - 6f * s - actSize, top = actTop, right = badgeRect.left - 6f * s, bottom = actTop + actSize };
            var editBtn = new D2D_RECT_F { left = delBtn.left - gap - actSize, top = actTop, right = delBtn.left - gap, bottom = actTop + actSize };
            var pinBtn = new D2D_RECT_F { left = editBtn.left - gap - actSize, top = actTop, right = editBtn.left - gap, bottom = actTop + actSize };
            var downBtn = new D2D_RECT_F { left = pinBtn.left - gap - actSize, top = actTop, right = pinBtn.left - gap, bottom = actTop + actSize };
            var upBtn = new D2D_RECT_F { left = downBtn.left - gap - actSize, top = actTop, right = downBtn.left - gap, bottom = actTop + actSize };

            DrawGhostIconBtn(rt, upBtn, 4f * s, VectorIconKind.ChevronUp, 11.5f * s, palette, index > 0 ? hoverX : -1f, index > 0 ? hoverY : -1f, index > 0 ? palette.SecondaryText : palette.MutedText);
            DrawGhostIconBtn(rt, downBtn, 4f * s, VectorIconKind.ChevronDown, 11.5f * s, palette, index < totalCount - 1 ? hoverX : -1f, index < totalCount - 1 ? hoverY : -1f, index < totalCount - 1 ? palette.SecondaryText : palette.MutedText);
            DrawGhostIconBtn(rt, pinBtn, 4f * s, VectorIconKind.Pin, 12f * s, palette, hoverX, hoverY, item.PinnedToTaskbar ? palette.Accent : palette.SecondaryText, item.PinnedToTaskbar);
            DrawGhostIconBtn(rt, editBtn, 4f * s, VectorIconKind.Pencil, 12f * s, palette, hoverX, hoverY, palette.SecondaryText);
            DrawGhostIconBtn(rt, delBtn, 4f * s, VectorIconKind.Close, 11f * s, palette, hoverX, hoverY, palette.Overdue);

            if (index > 0)
            {
                zones.Add(new FlyoutHitZone(upBtn, FlyoutActionKind.MoveEventUp, EventId: item.Id));
            }

            if (index < totalCount - 1)
            {
                zones.Add(new FlyoutHitZone(downBtn, FlyoutActionKind.MoveEventDown, EventId: item.Id));
            }

            zones.Add(new FlyoutHitZone(pinBtn, FlyoutActionKind.TogglePinEvent, EventId: item.Id));
            zones.Add(new FlyoutHitZone(editBtn, FlyoutActionKind.EditEvent, EventId: item.Id));
            zones.Add(new FlyoutHitZone(delBtn, FlyoutActionKind.DeleteEvent, EventId: item.Id));

            textRight = upBtn.left - 6f * s;
        }
        else if (item.PinnedToTaskbar)
        {
            // Subtle pin dot on right beside badge when pinned
            float dotX = badgeRect.left - 8f * s;
            float dotY = row.top + (row.bottom - row.top) / 2f;
            D2DRenderContext.FillEllipse(rt, dotX, dotY, 2f * s, 2f * s, isActive ? palette.Accent : palette.MutedText);
            textRight = dotX - 6f * s;
        }

        // Row click selects event on taskbar
        zones.Add(new FlyoutHitZone(row, FlyoutActionKind.SelectPinnedEvent, EventId: item.Id));

        // Title + Subtitle
        float textLeft = pad + iconSize + 10f * s;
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
        List<FlyoutHitZone> zones)
    {
        float pad = 14f * s;
        float headerH = 40f * s;
        float footerH = 44f * s;

        // Top bar
        D2DRenderContext.FillRect(rt, new D2D_RECT_F { left = 0, top = 0, right = widthPx, bottom = headerH }, palette.FlyoutChromeBg);
        D2DRenderContext.DrawLine(rt, 0, headerH, widthPx, headerH, palette.Divider, 1f);

        IDWriteTextFormat* headerFmt = context.GetOrCreateTextFormat(13f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD);
        IDWriteTextFormat* labelFmt = context.GetOrCreateTextFormat(11.5f * s);
        IDWriteTextFormat* btnFmt = context.GetOrCreateTextFormat(11.5f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_MEDIUM, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);

        var backBtn = new D2D_RECT_F { left = pad - 4f * s, top = 7f * s, right = pad + 52f * s, bottom = headerH - 7f * s };
        DrawGhostTextIconBtn(rt, backBtn, 4f * s, VectorIconKind.ChevronLeft, "返回", btnFmt, palette, hoverX, hoverY, s);
        zones.Add(new FlyoutHitZone(backBtn, FlyoutActionKind.BackToList));

        string titleText = draft.EditingEventId is null ? "新建倒数日" : "编辑倒数日";
        context.DrawText(rt, titleText, headerFmt, new D2D_RECT_F { left = backBtn.right + 8f * s, top = 0, right = widthPx - pad, bottom = headerH }, palette.PrimaryText);

        float y = headerH + 10f * s;

        // 1. Event Title input (native EDIT sits inside)
        context.DrawText(rt, "事件名称", labelFmt, new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + 16f * s }, palette.SecondaryText);
        y += 18f * s;
        var titleBoxFrame = new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + 30f * s };
        D2DRenderContext.FillRoundedRect(rt, titleBoxFrame, 4f * s, palette.ControlSurfaceBg);
        D2DRenderContext.DrawRoundedRect(rt, titleBoxFrame, 4f * s, palette.FlyoutBorder, 1f);
        var editInnerRect = new D2D_RECT_F { left = titleBoxFrame.left + 8f * s, top = titleBoxFrame.top + 4f * s, right = titleBoxFrame.right - 8f * s, bottom = titleBoxFrame.bottom - 4f * s };

        // 2. Monochrome Vector Icon picker
        y += 36f * s;
        context.DrawText(rt, "图标", labelFmt, new D2D_RECT_F { left = pad, top = y, right = pad + 44f * s, bottom = y + 26f * s }, palette.SecondaryText);
        float iconStart = pad + 46f * s;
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
                D2DRenderContext.DrawRoundedRect(rt, r, 4f * s, palette.Accent, 1f);
            }
            else if (HitTest(r, hoverX, hoverY))
            {
                D2DRenderContext.FillRoundedRect(rt, r, 4f * s, palette.FlyoutRowHoverBg);
            }
            else
            {
                D2DRenderContext.DrawRoundedRect(rt, r, 4f * s, palette.Divider, 1f);
            }

            float isize = 13.5f * s;
            VectorIcons.Draw(context, rt, kind, x + (iconSlotW - isize) / 2f, y + (26f * s - isize) / 2f, isize, sel ? palette.Accent : palette.SecondaryText, s);
            zones.Add(new FlyoutHitZone(r, FlyoutActionKind.SelectGlyph, StringParam: key));
        }

        // 3. Rule Kind segmented control
        y += 34f * s;
        context.DrawText(rt, "重复周期", labelFmt, new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + 16f * s }, palette.SecondaryText);
        y += 18f * s;
        var segRect = new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + 28f * s };
        D2DRenderContext.FillRoundedRect(rt, segRect, 4f * s, palette.FlyoutChromeBg);
        D2DRenderContext.DrawRoundedRect(rt, segRect, 4f * s, palette.Divider, 1f);
        float tabW = (segRect.right - segRect.left - 4f * s) / 5f;
        for (int i = 0; i < RuleLabels.Length; i++)
        {
            float x = segRect.left + 2f * s + i * tabW;
            var r = new D2D_RECT_F { left = x, top = segRect.top + 2f * s, right = x + tabW, bottom = segRect.bottom - 2f * s };
            bool sel = draft.RuleKindIndex == i;
            if (sel)
            {
                D2DRenderContext.FillRoundedRect(rt, r, 3f * s, palette.ControlSurfaceBg);
                D2DRenderContext.DrawRoundedRect(rt, r, 3f * s, palette.FlyoutBorder, 1f);
            }

            context.DrawText(rt, RuleLabels[i], btnFmt, r, sel ? palette.PrimaryText : palette.SecondaryText);
            zones.Add(new FlyoutHitZone(r, FlyoutActionKind.SelectRuleKind, IntParam: i));
        }

        // 4. Date steppers, optional inline calendar & target time
        y += 34f * s;
        if (draft.RuleKindIndex == 4)
        {
            float wdW = (widthPx - (pad * 2) - (6 * 4f * s)) / 7f;
            for (int d = 0; d < 7; d++)
            {
                float x = pad + d * (wdW + 4f * s);
                var r = new D2D_RECT_F { left = x, top = y, right = x + wdW, bottom = y + 26f * s };
                bool sel = (int)draft.WeeklyDay == d;
                DrawBorderedPill(rt, r, 4f * s, "周" + WeekdayLabels[d], btnFmt, palette, hoverX, hoverY, sel);
                zones.Add(new FlyoutHitZone(r, FlyoutActionKind.SelectWeekday, IntParam: d));
            }

            y += 34f * s;
        }
        else
        {
            float colX = pad;
            if (draft.RuleKindIndex == 0)
            {
                DrawBorderedStepper(rt, colX, y, 94f * s, 26f * s, s, $"{draft.Year}年", btnFmt, palette, hoverX, hoverY, FlyoutActionKind.StepYear, zones);
                colX += 98f * s;
                DrawBorderedStepper(rt, colX, y, 86f * s, 26f * s, s, $"{draft.Month}月", btnFmt, palette, hoverX, hoverY, FlyoutActionKind.StepMonth, zones);
                colX += 90f * s;
                DrawBorderedStepper(rt, colX, y, 86f * s, 26f * s, s, $"{draft.Day}日", btnFmt, palette, hoverX, hoverY, FlyoutActionKind.StepDay, zones);
                colX += 90f * s;

                var calBtn = new D2D_RECT_F { left = colX, top = y, right = widthPx - pad, bottom = y + 26f * s };
                DrawBorderedPill(rt, calBtn, 4f * s, draft.IsCalendarPopupOpen ? "收起" : "日历", btnFmt, palette, hoverX, hoverY, draft.IsCalendarPopupOpen);
                zones.Add(new FlyoutHitZone(calBtn, FlyoutActionKind.ToggleCalendarPopup));
            }
            else
            {
                if (draft.RuleKindIndex is 1 or 2)
                {
                    string mLabel = draft.RuleKindIndex == 2 ? $"农{draft.Month}月" : $"{draft.Month}月";
                    DrawBorderedStepper(rt, colX, y, 92f * s, 26f * s, s, mLabel, btnFmt, palette, hoverX, hoverY, FlyoutActionKind.StepMonth, zones);
                    colX += 98f * s;
                }

                string dLabel = draft.RuleKindIndex == 2 && draft.Day <= 10 ? $"初{draft.Day}" : $"{draft.Day}日";
                DrawBorderedStepper(rt, colX, y, 92f * s, 26f * s, s, dLabel, btnFmt, palette, hoverX, hoverY, FlyoutActionKind.StepDay, zones);

                if (draft.RuleKindIndex == 2)
                {
                    var leapBtn = new D2D_RECT_F { left = colX + 98f * s, top = y, right = widthPx - pad, bottom = y + 26f * s };
                    DrawBorderedPill(rt, leapBtn, 4f * s, draft.IsLeapMonth ? "闰月✓" : "闰月", btnFmt, palette, hoverX, hoverY, draft.IsLeapMonth);
                    zones.Add(new FlyoutHitZone(leapBtn, FlyoutActionKind.ToggleLeapMonth));
                }
            }

            y += 30f * s;

            if (draft.RuleKindIndex == 0)
            {
                (string Label, int Days)[] presets = [("+7天", 7), ("+30天", 30), ("+100天", 100), ("年底", -1)];
                float pW = (widthPx - (pad * 2) - (3 * 6f * s)) / 4f;
                for (int i = 0; i < presets.Length; i++)
                {
                    float x = pad + i * (pW + 6f * s);
                    var r = new D2D_RECT_F { left = x, top = y, right = x + pW, bottom = y + 22f * s };
                    DrawBorderedPill(rt, r, 4f * s, presets[i].Label, btnFmt, palette, hoverX, hoverY, selected: false);
                    zones.Add(new FlyoutHitZone(r, FlyoutActionKind.ApplyQuickPresetDays, IntParam: presets[i].Days));
                }

                y += 26f * s;

                if (draft.IsCalendarPopupOpen)
                {
                    RenderInlineCalendar(rt, pad, y, widthPx - (pad * 2), 138f * s, s, draft, palette, hoverX, hoverY, labelFmt, btnFmt, zones);
                    y += 144f * s;
                }

                // Target HH:mm time row
                context.DrawText(rt, "目标时刻", labelFmt, new D2D_RECT_F { left = pad, top = y, right = pad + 56f * s, bottom = y + 24f * s }, palette.SecondaryText);
                float tX = pad + 58f * s;
                DrawBorderedStepper(rt, tX, y, 82f * s, 24f * s, s, $"{draft.Hour:00}时", btnFmt, palette, hoverX, hoverY, FlyoutActionKind.StepHour, zones);
                context.DrawText(rt, ":", btnFmt, new D2D_RECT_F { left = tX + 82f * s, top = y, right = tX + 92f * s, bottom = y + 24f * s }, palette.SecondaryText);
                DrawBorderedStepper(rt, tX + 92f * s, y, 82f * s, 24f * s, s, $"{draft.Minute:00}分", btnFmt, palette, hoverX, hoverY, FlyoutActionKind.StepMinute, zones);
                context.DrawText(rt, "可选", labelFmt, new D2D_RECT_F { left = tX + 180f * s, top = y, right = widthPx - pad, bottom = y + 24f * s }, palette.MutedText);
                y += 28f * s;
            }
            else if (draft.RuleKindIndex == 2)
            {
                var previewItem = new CountdownItem { Title = draft.Title, Rule = draft.BuildRule() };
                var (nextSolar, _) = Core.Scheduling.CountdownCalculator.ResolveTargetOccurrence(previewItem.Rule, DateOnly.FromDateTime(nowLocal), nowLocal);
                context.DrawText(rt, $"下次对应公历：{nextSolar:yyyy-MM-dd}", labelFmt, new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + 20f * s }, palette.Accent);
                y += 22f * s;
            }
        }

        // 5. Display Mode segmented control
        context.DrawText(rt, "计数单位", labelFmt, new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + 16f * s }, palette.SecondaryText);
        y += 16f * s;
        var modeSeg = new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + 26f * s };
        D2DRenderContext.FillRoundedRect(rt, modeSeg, 4f * s, palette.FlyoutChromeBg);
        D2DRenderContext.DrawRoundedRect(rt, modeSeg, 4f * s, palette.Divider, 1f);
        float modeW = (modeSeg.right - modeSeg.left - 4f * s) / 3f;
        for (int i = 0; i < DisplayModeLabels.Length; i++)
        {
            float x = modeSeg.left + 2f * s + i * modeW;
            var r = new D2D_RECT_F { left = x, top = modeSeg.top + 2f * s, right = x + modeW, bottom = modeSeg.bottom - 2f * s };
            bool sel = (int)draft.DisplayMode == i;
            if (sel)
            {
                D2DRenderContext.FillRoundedRect(rt, r, 3f * s, palette.ControlSurfaceBg);
                D2DRenderContext.DrawRoundedRect(rt, r, 3f * s, palette.FlyoutBorder, 1f);
            }

            context.DrawText(rt, DisplayModeLabels[i], btnFmt, r, sel ? palette.PrimaryText : palette.SecondaryText);
            zones.Add(new FlyoutHitZone(r, FlyoutActionKind.SelectDisplayMode, IntParam: i));
        }

        // 6. Warning threshold & Overdue behavior
        y += 32f * s;
        context.DrawText(rt, "提前预警", labelFmt, new D2D_RECT_F { left = pad, top = y, right = pad + 52f * s, bottom = y + 24f * s }, palette.SecondaryText);
        DrawBorderedStepper(rt, pad + 54f * s, y, 88f * s, 24f * s, s, $"{draft.WarningDaysThreshold} 天", btnFmt, palette, hoverX, hoverY, FlyoutActionKind.StepWarningDays, zones);

        context.DrawText(rt, "过期后", labelFmt, new D2D_RECT_F { left = widthPx - pad - 134f * s, top = y, right = widthPx - pad - 92f * s, bottom = y + 24f * s }, palette.SecondaryText);
        var overdueBtn = new D2D_RECT_F { left = widthPx - pad - 90f * s, top = y, right = widthPx - pad, bottom = y + 24f * s };
        DrawBorderedPill(rt, overdueBtn, 4f * s, draft.OverdueBehavior == OverdueBehavior.HideAfterTarget ? "自动隐藏" : "显示已过", btnFmt, palette, hoverX, hoverY, draft.OverdueBehavior == OverdueBehavior.HideAfterTarget);
        zones.Add(new FlyoutHitZone(overdueBtn, FlyoutActionKind.CycleOverdueBehavior));

        // 7. Accent Dot + Pin Toggle
        y += 32f * s;
        for (int i = 0; i < AccentOrder.Length; i++)
        {
            float cx = pad + 10f * s + i * 24f * s;
            float cy = y + 12f * s;
            D2D1_COLOR_F swatch = FluentThemePalette.ResolveEventDotColor(AccentOrder[i], palette);
            D2DRenderContext.FillEllipse(rt, cx, cy, 6f * s, 6f * s, swatch);
            if (draft.Accent == AccentOrder[i])
            {
                D2DRenderContext.DrawRoundedRect(rt, new D2D_RECT_F { left = cx - 9f * s, top = cy - 9f * s, right = cx + 9f * s, bottom = cy + 9f * s }, 9f * s, palette.PrimaryText, 1.2f);
            }

            zones.Add(new FlyoutHitZone(new D2D_RECT_F { left = cx - 10f * s, top = cy - 10f * s, right = cx + 10f * s, bottom = cy + 10f * s }, FlyoutActionKind.SelectAccent, IntParam: (int)AccentOrder[i]));
        }

        var pinToggle = new D2D_RECT_F { left = widthPx - pad - 106f * s, top = y, right = widthPx - pad, bottom = y + 24f * s };
        DrawBorderedPill(rt, pinToggle, 4f * s, draft.PinnedToTaskbar ? "✓ 置顶到任务栏" : "仅面板内展示", btnFmt, palette, hoverX, hoverY, draft.PinnedToTaskbar);
        zones.Add(new FlyoutHitZone(pinToggle, FlyoutActionKind.ToggleDraftPinned));

        // Footer chrome bar
        float footTop = heightPx - footerH;
        D2DRenderContext.FillRect(rt, new D2D_RECT_F { left = 0, top = footTop, right = widthPx, bottom = heightPx }, palette.FlyoutChromeBg);
        D2DRenderContext.DrawLine(rt, 0, footTop, widthPx, footTop, palette.Divider, 1f);

        var saveBtn = new D2D_RECT_F { left = widthPx - pad - 82f * s, top = footTop + 8f * s, right = widthPx - pad, bottom = heightPx - 8f * s };
        var cancelBtn = new D2D_RECT_F { left = saveBtn.left - 72f * s, top = footTop + 8f * s, right = saveBtn.left - 8f * s, bottom = heightPx - 8f * s };

        DrawBorderedPill(rt, cancelBtn, 4f * s, "取消", btnFmt, palette, hoverX, hoverY, selected: false);
        DrawPrimaryButton(rt, saveBtn, 4f * s, "保存", btnFmt, palette, hoverX, hoverY);

        zones.Add(new FlyoutHitZone(cancelBtn, FlyoutActionKind.BackToList));
        zones.Add(new FlyoutHitZone(saveBtn, FlyoutActionKind.SaveDraft));

        return editInnerRect;
    }

    private void RenderInlineCalendar(
        ID2D1RenderTarget* rt,
        float x,
        float y,
        float width,
        float height,
        float s,
        EventEditorDraft draft,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        IDWriteTextFormat* labelFmt,
        IDWriteTextFormat* btnFmt,
        List<FlyoutHitZone> zones)
    {
        var box = new D2D_RECT_F { left = x, top = y, right = x + width, bottom = y + height };
        D2DRenderContext.FillRoundedRect(rt, box, 4f * s, palette.FlyoutChromeBg);
        D2DRenderContext.DrawRoundedRect(rt, box, 4f * s, palette.FlyoutBorder, 1f);

        int viewYear = Math.Clamp(draft.CalendarViewYear, 1900, 2100);
        int viewMonth = Math.Clamp(draft.CalendarViewMonth, 1, 12);

        float navH = 22f * s;
        var prevBtn = new D2D_RECT_F { left = x + 4f * s, top = y + 2f * s, right = x + 28f * s, bottom = y + navH };
        var nextBtn = new D2D_RECT_F { left = x + width - 28f * s, top = y + 2f * s, right = x + width - 4f * s, bottom = y + navH };
        DrawGhostIconBtn(rt, prevBtn, 3f * s, VectorIconKind.ChevronLeft, 11f * s, palette, hoverX, hoverY, palette.SecondaryText);
        DrawGhostIconBtn(rt, nextBtn, 3f * s, VectorIconKind.ChevronRight, 11f * s, palette, hoverX, hoverY, palette.SecondaryText);
        zones.Add(new FlyoutHitZone(prevBtn, FlyoutActionKind.StepCalendarMonth, IntParam: -1));
        zones.Add(new FlyoutHitZone(nextBtn, FlyoutActionKind.StepCalendarMonth, IntParam: 1));

        context.DrawText(rt, $"{viewYear}年 {viewMonth}月", btnFmt, new D2D_RECT_F { left = prevBtn.right, top = y + 1f * s, right = nextBtn.left, bottom = y + navH }, palette.PrimaryText);

        float innerX = x + 6f * s;
        float cellW = (width - 12f * s) / 7f;
        float weekY = y + navH;
        IDWriteTextFormat* calFmt = context.GetOrCreateTextFormat(10.5f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_NORMAL, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);
        for (int c = 0; c < 7; c++)
        {
            context.DrawText(rt, CalendarHeaderWeekdays[c], calFmt, new D2D_RECT_F { left = innerX + c * cellW, top = weekY, right = innerX + (c + 1) * cellW, bottom = weekY + 14f * s }, palette.MutedText);
        }

        float gridY = weekY + 14f * s;
        float cellH = (height - navH - 16f * s) / 6f;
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
                left = innerX + col * cellW + 1f * s,
                top = gridY + row * cellH + 0.5f * s,
                right = innerX + (col + 1) * cellW - 1f * s,
                bottom = gridY + (row + 1) * cellH - 0.5f * s
            };

            bool inMonth = d.Month == viewMonth;
            bool isSelected = d.Year == draft.Year && d.Month == draft.Month && d.Day == draft.Day;
            bool isHovered = HitTest(cellRect, hoverX, hoverY);

            if (isSelected)
            {
                D2DRenderContext.FillRoundedRect(rt, cellRect, 3f * s, palette.Accent);
            }
            else if (isHovered)
            {
                D2DRenderContext.FillRoundedRect(rt, cellRect, 3f * s, palette.ControlHoverBg);
            }

            D2D1_COLOR_F fg = isSelected
                ? palette.BadgeTextOnAccent
                : (inMonth ? palette.PrimaryText : palette.MutedText);

            context.DrawText(rt, d.Day.ToString(System.Globalization.CultureInfo.InvariantCulture), calFmt, cellRect, fg);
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
        List<FlyoutHitZone> zones)
    {
        float pad = 14f * s;
        float headerH = 40f * s;

        D2DRenderContext.FillRect(rt, new D2D_RECT_F { left = 0, top = 0, right = widthPx, bottom = headerH }, palette.FlyoutChromeBg);
        D2DRenderContext.DrawLine(rt, 0, headerH, widthPx, headerH, palette.Divider, 1f);

        IDWriteTextFormat* headerFmt = context.GetOrCreateTextFormat(13f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD);
        IDWriteTextFormat* labelFmt = context.GetOrCreateTextFormat(12f * s);
        IDWriteTextFormat* btnFmt = context.GetOrCreateTextFormat(11.5f * s, DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_MEDIUM, DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);

        var backBtn = new D2D_RECT_F { left = pad - 4f * s, top = 7f * s, right = pad + 52f * s, bottom = headerH - 7f * s };
        DrawGhostTextIconBtn(rt, backBtn, 4f * s, VectorIconKind.ChevronLeft, "返回", btnFmt, palette, hoverX, hoverY, s);
        zones.Add(new FlyoutHitZone(backBtn, FlyoutActionKind.BackToList));

        context.DrawText(rt, "首选项与布局", headerFmt, new D2D_RECT_F { left = backBtn.right + 8f * s, top = 0, right = widthPx - pad, bottom = headerH }, palette.PrimaryText);

        float y = headerH + 4f * s;
        string anchorVal = settings.Anchor switch
        {
            DockAnchor.TrayLeft => "托盘左侧",
            DockAnchor.CustomOffset => $"自定义 ({settings.CustomOffsetX}px)",
            _ => "任务栏最左侧"
        };
        DrawPropertyRow(rt, widthPx, pad, ref y, s, "停靠位置", anchorVal, labelFmt, btnFmt, palette, hoverX, hoverY, FlyoutActionKind.CycleAnchor, zones);

        if (settings.Anchor == DockAnchor.CustomOffset)
        {
            DrawBorderedStepper(rt, widthPx - pad - 124f * s, y, 124f * s, 24f * s, s, $"X: {settings.CustomOffsetX}", btnFmt, palette, hoverX, hoverY, FlyoutActionKind.StepCustomOffset, zones);
            y += 28f * s;
        }

        string compactVal = settings.Compact switch
        {
            CompactMode.AlwaysCompact => "始终紧凑",
            CompactMode.AlwaysExpanded => "始终展开",
            _ => "自动适配"
        };
        DrawPropertyRow(rt, widthPx, pad, ref y, s, "显示形态", compactVal, labelFmt, btnFmt, palette, hoverX, hoverY, FlyoutActionKind.CycleCompactMode, zones);

        string themeVal = settings.Theme switch
        {
            ThemeMode.Dark => "深色",
            ThemeMode.Light => "浅色",
            _ => "跟随系统"
        };
        DrawPropertyRow(rt, widthPx, pad, ref y, s, "界面主题", themeVal, labelFmt, btnFmt, palette, hoverX, hoverY, FlyoutActionKind.CycleThemeMode, zones);
        DrawPropertyRow(rt, widthPx, pad, ref y, s, "挂载方式", settings.CompatibilityTopMostMode ? "独立置顶层 (推荐)" : "子窗口嵌入 (实验)", labelFmt, btnFmt, palette, hoverX, hoverY, FlyoutActionKind.ToggleCompatibilityTopMost, zones);
        DrawPropertyRow(rt, widthPx, pad, ref y, s, "副屏任务栏", settings.ShowOnSecondaryTaskbars ? "已开启" : "已关闭", labelFmt, btnFmt, palette, hoverX, hoverY, FlyoutActionKind.ToggleSecondaryTaskbars, zones);
        DrawPropertyRow(rt, widthPx, pad, ref y, s, "托盘应急图标", settings.ShowTrayIconFallback ? "已开启" : "已关闭", labelFmt, btnFmt, palette, hoverX, hoverY, FlyoutActionKind.ToggleTrayFallback, zones);
        DrawPropertyRow(rt, widthPx, pad, ref y, s, "悬停详情卡片", settings.EnableHoverTooltip ? "已开启" : "已关闭", labelFmt, btnFmt, palette, hoverX, hoverY, FlyoutActionKind.ToggleHoverTooltip, zones);
        DrawPropertyRow(rt, widthPx, pad, ref y, s, "全局快捷键", settings.EnableGlobalHotkey ? "Ctrl + Alt + D" : "已禁用", labelFmt, btnFmt, palette, hoverX, hoverY, FlyoutActionKind.ToggleGlobalHotkey, zones);
        DrawPropertyRow(rt, widthPx, pad, ref y, s, "开机自启动", settings.AutoStartWithWindows ? "已启用" : "未启用", labelFmt, btnFmt, palette, hoverX, hoverY, FlyoutActionKind.ToggleAutoStart, zones, drawDivider: false);

        float halfW = (widthPx - (pad * 2f) - 8f * s) / 2f;
        var holidayBtn = new D2D_RECT_F { left = pad, top = y + 6f * s, right = pad + halfW, bottom = y + 34f * s };
        DrawBorderedPill(rt, holidayBtn, 4f * s, $"  导入 {Core.Calendar.BuiltInHolidayPresets.SupportedPresetYear} 节假日", btnFmt, palette, hoverX, hoverY, selected: false);
        VectorIcons.Draw(context, rt, VectorIconKind.Calendar, holidayBtn.left + 12f * s, holidayBtn.top + 8f * s, 12.5f * s, palette.SecondaryText, s);
        zones.Add(new FlyoutHitZone(holidayBtn, FlyoutActionKind.LoadBuiltInHolidays));

        var importBtn = new D2D_RECT_F { left = holidayBtn.right + 8f * s, top = y + 6f * s, right = widthPx - pad, bottom = y + 34f * s };
        DrawBorderedPill(rt, importBtn, 4f * s, "   导入备份 (.tpp/.json)", btnFmt, palette, hoverX, hoverY, selected: false);
        VectorIcons.Draw(context, rt, VectorIconKind.Import, importBtn.left + 10f * s, importBtn.top + 8f * s, 12.5f * s, palette.SecondaryText, s);
        zones.Add(new FlyoutHitZone(importBtn, FlyoutActionKind.ImportBackup));

        var backupBtn = new D2D_RECT_F { left = pad, top = holidayBtn.bottom + 6f * s, right = widthPx - pad, bottom = holidayBtn.bottom + 34f * s };
        DrawBorderedPill(rt, backupBtn, 4f * s, "导出 Zstandard (.tpp.zst) 备份到桌面", btnFmt, palette, hoverX, hoverY, selected: false);
        VectorIcons.Draw(context, rt, VectorIconKind.Export, backupBtn.left + 12f * s, backupBtn.top + 8f * s, 13f * s, palette.SecondaryText, s);
        zones.Add(new FlyoutHitZone(backupBtn, FlyoutActionKind.ExportBackup));

        if (!string.IsNullOrEmpty(statusToast))
        {
            context.DrawText(rt, statusToast, labelFmt, new D2D_RECT_F { left = pad, top = backupBtn.bottom + 4f * s, right = widthPx - pad, bottom = heightPx - 4f * s }, palette.Today);
        }
    }

    private void DrawPropertyRow(
        ID2D1RenderTarget* rt,
        int widthPx,
        float pad,
        ref float y,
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
        var rowRect = new D2D_RECT_F { left = pad, top = y, right = widthPx - pad, bottom = y + 32f * s };
        context.DrawText(rt, label, labelFmt, new D2D_RECT_F { left = rowRect.left, top = rowRect.top, right = rowRect.right - 134f * s, bottom = rowRect.bottom }, palette.PrimaryText);

        var pillRect = new D2D_RECT_F { left = rowRect.right - 128f * s, top = rowRect.top + 4f * s, right = rowRect.right, bottom = rowRect.bottom - 4f * s };
        DrawBorderedPill(rt, pillRect, 4f * s, valueText, btnFmt, palette, hoverX, hoverY, selected: false);
        zones.Add(new FlyoutHitZone(rowRect, action));

        if (drawDivider)
        {
            D2DRenderContext.DrawLine(rt, pad, rowRect.bottom, widthPx - pad, rowRect.bottom, palette.Divider, 1f);
        }

        y += 33f * s;
    }

    private void DrawBorderedStepper(
        ID2D1RenderTarget* rt,
        float x,
        float y,
        float width,
        float height,
        float s,
        string centerText,
        IDWriteTextFormat* fmt,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        FlyoutActionKind action,
        List<FlyoutHitZone> zones)
    {
        float btnW = width < 94f * s ? 20f * s : 24f * s;
        var full = new D2D_RECT_F { left = x, top = y, right = x + width, bottom = y + height };
        var minusRect = new D2D_RECT_F { left = x, top = y, right = x + btnW, bottom = y + height };
        var valRect = new D2D_RECT_F { left = x + btnW, top = y, right = x + width - btnW, bottom = y + height };
        var plusRect = new D2D_RECT_F { left = x + width - btnW, top = y, right = x + width, bottom = y + height };

        D2DRenderContext.FillRoundedRect(rt, full, 4f * s, palette.ControlSurfaceBg);
        if (HitTest(minusRect, hoverX, hoverY))
        {
            D2DRenderContext.FillRoundedRect(rt, minusRect, 4f * s, palette.ControlHoverBg);
        }
        else if (HitTest(plusRect, hoverX, hoverY))
        {
            D2DRenderContext.FillRoundedRect(rt, plusRect, 4f * s, palette.ControlHoverBg);
        }

        D2DRenderContext.DrawRoundedRect(rt, full, 4f * s, palette.FlyoutBorder, 1f);
        D2DRenderContext.DrawLine(rt, x + btnW, y, x + btnW, y + height, palette.Divider, 1f);
        D2DRenderContext.DrawLine(rt, x + width - btnW, y, x + width - btnW, y + height, palette.Divider, 1f);

        context.DrawText(rt, "−", fmt, minusRect, palette.SecondaryText);
        context.DrawText(rt, centerText, fmt, valRect, palette.PrimaryText);
        context.DrawText(rt, "+", fmt, plusRect, palette.SecondaryText);

        zones.Add(new FlyoutHitZone(minusRect, action, IntParam: -1));
        zones.Add(new FlyoutHitZone(valRect, action, IntParam: 0));
        zones.Add(new FlyoutHitZone(plusRect, action, IntParam: 1));
    }

    private void DrawBorderedPill(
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
        D2D1_COLOR_F bg = selected ? palette.AccentSoftBg : (hovered ? palette.ControlHoverBg : palette.ControlSurfaceBg);
        D2D1_COLOR_F border = selected ? palette.Accent : palette.FlyoutBorder;
        D2D1_COLOR_F fg = selected ? palette.Accent : palette.PrimaryText;

        D2DRenderContext.FillRoundedRect(rt, rect, radius, bg);
        D2DRenderContext.DrawRoundedRect(rt, rect, radius, border, 1f);
        context.DrawText(rt, text, fmt, rect, fg);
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
        D2D1_COLOR_F bg = hovered ? FluentThemePalette.WithAlpha(palette.Accent, 0.88f) : palette.Accent;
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
            D2DRenderContext.FillRoundedRect(rt, rect, radius, palette.ControlHoverBg);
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
        bool filledAccent = false)
    {
        if (HitTest(rect, hoverX, hoverY))
        {
            D2DRenderContext.FillRoundedRect(rt, rect, radius, palette.ControlHoverBg);
        }

        float x = rect.left + (rect.right - rect.left - iconSize) / 2f;
        float y = rect.top + (rect.bottom - rect.top - iconSize) / 2f;
        VectorIcons.Draw(context, rt, icon, x, y, iconSize, fg, filledAccent: filledAccent);
    }

    private void DrawStatusChip(
        ID2D1RenderTarget* rt,
        D2D_RECT_F rect,
        float radius,
        string text,
        IDWriteTextFormat* fmt,
        ThemeColors palette,
        float hoverX,
        float hoverY,
        bool active)
    {
        bool hovered = HitTest(rect, hoverX, hoverY);
        if (active)
        {
            D2DRenderContext.FillRoundedRect(rt, rect, radius, palette.AccentSoftBg);
            context.DrawText(rt, text, fmt, rect, palette.Accent);
        }
        else if (hovered)
        {
            D2DRenderContext.FillRoundedRect(rt, rect, radius, palette.ControlHoverBg);
            context.DrawText(rt, text, fmt, rect, palette.PrimaryText);
        }
        else
        {
            context.DrawText(rt, text, fmt, rect, palette.SecondaryText);
        }
    }

    private static string FormatTodayHeader(DateTime nowLocal)
    {
        var today = DateOnly.FromDateTime(nowLocal);
        string lunarStr = "";
        if (today.Year is >= ChineseLunarCalendar.MinYear and <= ChineseLunarCalendar.MaxYear)
        {
            lunarStr = $" · {ChineseLunarCalendar.FromSolar(today).FormatChinese()}";
        }

        return $"{today:yyyy-MM-dd}{lunarStr}";
    }

    internal static bool HitTest(D2D_RECT_F rect, float x, float y) =>
        x >= rect.left && x <= rect.right && y >= rect.top && y <= rect.bottom;
}
