using System.Text.Json.Serialization;

namespace TaskbarCountdown.Core.Models;

public enum AccentPreset
{
    System = 0,
    SkyBlue = 1,
    Amber = 2,
    Emerald = 3,
    Coral = 4,
    Violet = 5
}

public enum CountdownDisplayMode
{
    DaysOnly = 0,
    WorkdaysOnly = 1,
    ExactHoursMinutes = 2
}

public enum OverdueBehavior
{
    ShowElapsedDays = 0,
    HideAfterTarget = 1,
    CountUpAsAnniversary = 2
}

public enum LunarLeapMonthPolicy
{
    /// <summary>Prefer non-leap month; if target itself is a leap month that does not exist this year, fall back to same regular month.</summary>
    FallbackToRegularMonth = 0,
    /// <summary>Match leap month only when present; otherwise skip to next year containing that leap month.</summary>
    StrictLeapMonth = 1
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(OnceRule), "once")]
[JsonDerivedType(typeof(SolarAnnualRule), "solar_annual")]
[JsonDerivedType(typeof(LunarAnnualRule), "lunar_annual")]
[JsonDerivedType(typeof(MonthlyRule), "monthly")]
[JsonDerivedType(typeof(WeeklyRule), "weekly")]
public closed record RecurrenceRule;

public sealed record OnceRule(DateOnly TargetDate, TimeOnly? TargetTime = null) : RecurrenceRule;

public sealed record SolarAnnualRule(int Month, int Day) : RecurrenceRule;

public sealed record LunarAnnualRule(
    int LunarMonth,
    int LunarDay,
    bool IsLeapMonth = false,
    LunarLeapMonthPolicy LeapPolicy = LunarLeapMonthPolicy.FallbackToRegularMonth) : RecurrenceRule;

public sealed record MonthlyRule(int DayOfMonth) : RecurrenceRule;

public sealed record WeeklyRule(DayOfWeek DayOfWeek) : RecurrenceRule;

public sealed record CountdownItem
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Title { get; init; }
    public string IconGlyph { get; init; } = "calendar";
    public required RecurrenceRule Rule { get; init; }
    public bool PinnedToTaskbar { get; init; } = true;
    public bool IsArchived { get; init; }
    public int SortOrder { get; init; }
    public AccentPreset Accent { get; init; } = AccentPreset.System;
    public CountdownDisplayMode DisplayMode { get; init; } = CountdownDisplayMode.DaysOnly;
    public int WarningDaysThreshold { get; init; } = 3;
    public OverdueBehavior OverdueBehavior { get; init; } = OverdueBehavior.ShowElapsedDays;
    public DateOnly? CycleAnchorDate { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}

public enum DockAnchor
{
    TrayLeft = 0,
    TaskbarLeft = 1,
    CustomOffset = 2
}

public enum ThemeMode
{
    Auto = 0,
    Light = 1,
    Dark = 2
}

public enum CompactMode
{
    Auto = 0,
    AlwaysCompact = 1,
    AlwaysExpanded = 2
}

public enum BackdropMode
{
    Acrylic = 0,
    Mica = 1,
    Solid = 2
}

public sealed record TaskbarSettings
{
    public DockAnchor Anchor { get; init; } = DockAnchor.TaskbarLeft;
    public int CustomOffsetX { get; init; }
    public ThemeMode Theme { get; init; } = ThemeMode.Auto;
    public BackdropMode Backdrop { get; init; } = BackdropMode.Acrylic;
    public CompactMode Compact { get; init; } = CompactMode.Auto;
    public bool ShowOnSecondaryTaskbars { get; init; }
    /// <summary>
    /// True (default): decoupled TopMost overlay (zero cross-process explorer input-queue lag on Win11).
    /// False: experimental cross-process SetParent child window.
    /// </summary>
    public bool CompatibilityTopMostMode { get; init; } = true;
    public bool ShowTrayIconFallback { get; init; }
    public bool EnableGlobalHotkey { get; init; } = true;
    public bool EnableHoverTooltip { get; init; } = true;
    public int BuiltInHolidayYear { get; init; } = 2027;
    public int RotateIntervalSeconds { get; init; } = 12;
    public bool AutoStartWithWindows { get; init; }
    public float FontScale { get; init; } = 1.0f;
}

public sealed record HolidayCalendarConfig
{
    public List<DateOnly> StatutoryHolidays { get; init; } = [];
    public List<DateOnly> AdjustedWorkdays { get; init; } = [];
}

public sealed record AppStateDocument
{
    public int SchemaVersion { get; init; } = 4;
    public TaskbarSettings Settings { get; init; } = new();
    public HolidayCalendarConfig Holidays { get; init; } = new();
    public List<CountdownItem> Events { get; init; } = [];
}

public enum UrgencyLevel
{
    Normal = 0,
    Warning = 1,
    Today = 2,
    Overdue = 3
}

public sealed record UpcomingCountdown(
    CountdownItem Event,
    DateOnly TargetDate,
    DateTime TargetDateTime,
    int RemainingValue,
    TimeSpan RemainingTimeSpan,
    double ProgressRatio,
    UrgencyLevel Urgency,
    string UnitLabel,
    string SecondaryDateLabel);

public sealed record TodayCountdown(
    CountdownItem Event,
    DateOnly TargetDate,
    DateTime TargetDateTime,
    TimeSpan RemainingTimeSpan,
    string SecondaryDateLabel);

public sealed record OverdueCountdown(
    CountdownItem Event,
    DateOnly TargetDate,
    int ElapsedDays,
    string UnitLabel,
    string SecondaryDateLabel,
    bool IsPositiveAnniversary = false);

public sealed record ArchivedCountdown(CountdownItem Event);

public union CountdownEvaluation(
    UpcomingCountdown,
    TodayCountdown,
    OverdueCountdown,
    ArchivedCountdown);
