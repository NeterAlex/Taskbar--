using TaskbarCountdown.Core.Models;
using Windows.Win32.Graphics.Direct2D.Common;

namespace TaskbarCountdown.Rendering;

internal enum FlyoutPage
{
    List = 0,
    Editor = 1,
    Settings = 2
}

internal sealed class EventEditorDraft
{
    public Guid? EditingEventId { get; set; }
    public string Title { get; set; } = "新倒数日";
    public string IconGlyph { get; set; } = "calendar";
    public int RuleKindIndex { get; set; } // 0=Once, 1=SolarAnnual, 2=LunarAnnual, 3=Monthly, 4=Weekly
    public int Year { get; set; } = 2026;
    public int Month { get; set; } = 12;
    public int Day { get; set; } = 31;
    public int Hour { get; set; }
    public int Minute { get; set; }
    public bool IsLeapMonth { get; set; }
    public DayOfWeek WeeklyDay { get; set; } = DayOfWeek.Friday;
    public CountdownDisplayMode DisplayMode { get; set; } = CountdownDisplayMode.DaysOnly;
    public AccentPreset Accent { get; set; } = AccentPreset.System;
    public bool PinnedToTaskbar { get; set; } = true;
    public int WarningDaysThreshold { get; set; } = 3;
    public OverdueBehavior OverdueBehavior { get; set; } = OverdueBehavior.ShowElapsedDays;
    public bool IsCalendarPopupOpen { get; set; }
    public int CalendarViewYear { get; set; } = 2026;
    public int CalendarViewMonth { get; set; } = 12;

    public static EventEditorDraft FromNew(DateTime nowLocal)
    {
        DateTime target = nowLocal.Date.AddDays(7);
        return new EventEditorDraft
        {
            Title = string.Empty,
            IconGlyph = "calendar",
            RuleKindIndex = 0,
            Year = target.Year,
            Month = target.Month,
            Day = target.Day,
            Hour = 0,
            Minute = 0,
            CalendarViewYear = target.Year,
            CalendarViewMonth = target.Month
        };
    }

    public static EventEditorDraft FromExisting(CountdownItem item, DateTime nowLocal)
    {
        var draft = new EventEditorDraft
        {
            EditingEventId = item.Id,
            Title = item.Title,
            IconGlyph = item.IconGlyph,
            DisplayMode = item.DisplayMode,
            Accent = item.Accent,
            PinnedToTaskbar = item.PinnedToTaskbar,
            WarningDaysThreshold = item.WarningDaysThreshold,
            OverdueBehavior = item.OverdueBehavior,
            Year = nowLocal.Year,
            Month = nowLocal.Month,
            Day = nowLocal.Day,
            CalendarViewYear = nowLocal.Year,
            CalendarViewMonth = nowLocal.Month
        };

        switch (item.Rule)
        {
            case OnceRule once:
                draft.RuleKindIndex = 0;
                draft.Year = once.TargetDate.Year;
                draft.Month = once.TargetDate.Month;
                draft.Day = once.TargetDate.Day;
                draft.Hour = once.TargetTime?.Hour ?? 0;
                draft.Minute = once.TargetTime?.Minute ?? 0;
                draft.CalendarViewYear = once.TargetDate.Year;
                draft.CalendarViewMonth = once.TargetDate.Month;
                break;
            case SolarAnnualRule solar:
                draft.RuleKindIndex = 1;
                draft.Month = solar.Month;
                draft.Day = solar.Day;
                break;
            case LunarAnnualRule lunar:
                draft.RuleKindIndex = 2;
                draft.Month = lunar.LunarMonth;
                draft.Day = lunar.LunarDay;
                draft.IsLeapMonth = lunar.IsLeapMonth;
                break;
            case MonthlyRule monthly:
                draft.RuleKindIndex = 3;
                draft.Day = monthly.DayOfMonth;
                break;
            case WeeklyRule weekly:
                draft.RuleKindIndex = 4;
                draft.WeeklyDay = weekly.DayOfWeek;
                break;
        }

        return draft;
    }

    public RecurrenceRule BuildRule() => RuleKindIndex switch
    {
        1 => new SolarAnnualRule(Math.Clamp(Month, 1, 12), Math.Clamp(Day, 1, 31)),
        2 => new LunarAnnualRule(Math.Clamp(Month, 1, 12), Math.Clamp(Day, 1, 30), IsLeapMonth),
        3 => new MonthlyRule(Math.Clamp(Day, 1, 31)),
        4 => new WeeklyRule(WeeklyDay),
        _ => new OnceRule(
            new DateOnly(
                Math.Clamp(Year, 1900, 2100),
                Math.Clamp(Month, 1, 12),
                Math.Clamp(Day, 1, DateTime.DaysInMonth(Math.Clamp(Year, 1900, 2100), Math.Clamp(Month, 1, 12)))),
            (Hour != 0 || Minute != 0 || DisplayMode == CountdownDisplayMode.ExactHoursMinutes)
                ? new TimeOnly(Math.Clamp(Hour, 0, 23), Math.Clamp(Minute, 0, 59))
                : null)
    };
}

internal enum FlyoutActionKind
{
    None = 0,
    OpenNewEditor,
    OpenSettings,
    BackToList,
    SelectPinnedEvent,
    TogglePinEvent,
    MoveEventUp,
    MoveEventDown,
    ReorderEvent,
    EditEvent,
    DeleteEvent,

    // Editor actions
    FocusTitleEdit,
    ClearDraftTitle,
    SelectGlyph,
    SelectRuleKind,
    StepYear,
    StepMonth,
    StepDay,
    ToggleCalendarPopup,
    StepCalendarMonth,
    PickCalendarDate,
    StepHour,
    StepMinute,
    ApplyQuickTime,
    ToggleLeapMonth,
    SelectWeekday,
    ApplyQuickPresetDays,
    SelectDisplayMode,
    StepWarningDays,
    CycleOverdueBehavior,
    SelectAccent,
    ToggleDraftPinned,
    DeleteDraftEvent,
    SaveDraft,

    // Settings actions
    OpenComboMenu,
    CloseComboMenu,
    SetAnchor,
    SetCompactMode,
    SetThemeMode,
    SetBackdropMode,
    CycleAnchor,
    StepCustomOffset,
    CycleCompactMode,
    CycleThemeMode,
    CycleBackdropMode,
    ToggleAdvancedSettings,
    ToggleSecondaryTaskbars,
    ToggleTrayFallback,
    ToggleHoverTooltip,
    ToggleGlobalHotkey,
    ToggleAutoStart,
    LoadBuiltInHolidays,
    ImportBackup,
    ExportBackup
}

internal enum ComboMenuTarget
{
    None = 0,
    Anchor = 1,
    Compact = 2,
    Theme = 3,
    Backdrop = 4
}

internal readonly record struct FlyoutInteractionState(
    float HoverX,
    float HoverY,
    FlyoutHitZone? PressedZone = null,
    int FocusedZoneIndex = -1,
    bool ShowFocusVisual = false,
    ComboMenuTarget OpenComboMenu = ComboMenuTarget.None);

internal readonly record struct FlyoutHitZone(
    D2D_RECT_F Bounds,
    FlyoutActionKind Action,
    int IntParam = 0,
    Guid EventId = default,
    string? StringParam = null,
    string? Tooltip = null,
    bool IsFocusable = true,
    float CornerRadius = 4f);

internal readonly record struct ListDragState(
    Guid DraggedEventId,
    int TargetIndex,
    float FloatingTopPx,
    bool IsDragging);

internal sealed record FlyoutRenderResult(
    int WidthPx,
    int HeightPx,
    D2D_RECT_F? TitleEditBoxRect,
    List<FlyoutHitZone> HitZones);
