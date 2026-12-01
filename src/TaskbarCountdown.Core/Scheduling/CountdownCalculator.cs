using TaskbarCountdown.Core.Calendar;
using TaskbarCountdown.Core.Models;

namespace TaskbarCountdown.Core.Scheduling;

public sealed class WorkdayCalendar
{
    private readonly HashSet<DateOnly> _holidays;
    private readonly HashSet<DateOnly> _adjustedWorkdays;

    public WorkdayCalendar(HolidayCalendarConfig? config = null)
    {
        _holidays = config is null ? [] : [.. config.StatutoryHolidays];
        _adjustedWorkdays = config is null ? [] : [.. config.AdjustedWorkdays];
    }

    public bool IsWorkday(DateOnly date)
    {
        if (_adjustedWorkdays.Contains(date))
        {
            return true;
        }

        if (_holidays.Contains(date))
        {
            return false;
        }

        return date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);
    }

    /// <summary>
    /// Counts workdays strictly after <paramref name="fromExclusive"/> up to and including <paramref name="toInclusive"/>.
    /// </summary>
    public int CountWorkdaysBetween(DateOnly fromExclusive, DateOnly toInclusive)
    {
        if (toInclusive <= fromExclusive)
        {
            return 0;
        }

        int count = 0;
        for (var cursor = fromExclusive.AddDays(1); cursor <= toInclusive; cursor = cursor.AddDays(1))
        {
            if (IsWorkday(cursor))
            {
                count++;
            }
        }

        return count;
    }
}

public static class CountdownCalculator
{
    public static CountdownEvaluation Evaluate(
        CountdownItem ev,
        DateTime nowLocal,
        WorkdayCalendar? workdayCalendar = null)
    {
        if (ev.IsArchived)
        {
            return new ArchivedCountdown(ev);
        }

        var today = DateOnly.FromDateTime(nowLocal);
        var (targetDate, targetDateTime) = ResolveTargetOccurrence(ev.Rule, today, nowLocal);
        string secondaryLabel = FormatSecondaryDate(targetDate);

        if (ev.Rule is OnceRule && targetDate < today)
        {
            if (ev.OverdueBehavior == OverdueBehavior.HideAfterTarget)
            {
                return new ArchivedCountdown(ev);
            }

            int elapsed = ev.DisplayMode == CountdownDisplayMode.WorkdaysOnly && workdayCalendar is not null
                ? workdayCalendar.CountWorkdaysBetween(targetDate, today)
                : today.DayNumber - targetDate.DayNumber;

            string unit = ev.DisplayMode == CountdownDisplayMode.WorkdaysOnly ? "工作日" : "天";
            bool isAnniversary = ev.OverdueBehavior == OverdueBehavior.CountUpAsAnniversary;
            return new OverdueCountdown(ev, targetDate, elapsed, unit, secondaryLabel, isAnniversary);
        }

        if (targetDate == today)
        {
            TimeSpan remainingSpan = targetDateTime > nowLocal ? targetDateTime - nowLocal : TimeSpan.Zero;
            return new TodayCountdown(ev, targetDate, targetDateTime, remainingSpan, secondaryLabel);
        }

        int remainingDays = targetDate.DayNumber - today.DayNumber;
        int displayValue = ev.DisplayMode switch
        {
            CountdownDisplayMode.WorkdaysOnly => (workdayCalendar ?? new WorkdayCalendar()).CountWorkdaysBetween(today, targetDate),
            CountdownDisplayMode.ExactHoursMinutes => Math.Max(0, (int)Math.Ceiling((targetDateTime - nowLocal).TotalHours)),
            _ => remainingDays
        };

        string unitLabel = ev.DisplayMode switch
        {
            CountdownDisplayMode.WorkdaysOnly => "工作日",
            CountdownDisplayMode.ExactHoursMinutes => (targetDateTime - nowLocal).TotalDays >= 2 ? "天" : "小时",
            _ => "天"
        };

        if (ev.DisplayMode == CountdownDisplayMode.ExactHoursMinutes && (targetDateTime - nowLocal).TotalDays >= 2)
        {
            displayValue = remainingDays;
        }

        UrgencyLevel urgency = remainingDays <= Math.Max(0, ev.WarningDaysThreshold)
            ? UrgencyLevel.Warning
            : UrgencyLevel.Normal;

        double progress = ComputeProgressRatio(ev, today, targetDate);

        return new UpcomingCountdown(
            ev,
            targetDate,
            targetDateTime,
            displayValue,
            targetDateTime > nowLocal ? targetDateTime - nowLocal : TimeSpan.Zero,
            progress,
            urgency,
            unitLabel,
            secondaryLabel);
    }

    public static (DateOnly Date, DateTime DateTime) ResolveTargetOccurrence(
        RecurrenceRule rule,
        DateOnly today,
        DateTime nowLocal)
    {
        return rule switch
        {
            OnceRule once => (
                once.TargetDate,
                once.TargetDate.ToDateTime(once.TargetTime ?? TimeOnly.MinValue)),

            SolarAnnualRule solar => ResolveSolarAnnual(solar.Month, solar.Day, today),
            LunarAnnualRule lunar => ResolveLunarAnnual(lunar, today),
            MonthlyRule monthly => ResolveMonthly(monthly.DayOfMonth, today),
            WeeklyRule weekly => ResolveWeekly(weekly.DayOfWeek, today),
            _ => (today, today.ToDateTime(TimeOnly.MinValue))
        };
    }

    public static TimeSpan GetDelayUntilNextMidnight(DateTime nowLocal)
    {
        DateTime nextMidnight = nowLocal.Date.AddDays(1);
        TimeSpan delta = nextMidnight - nowLocal;
        return delta > TimeSpan.FromMilliseconds(50) ? delta : TimeSpan.FromMilliseconds(50);
    }

    private static (DateOnly, DateTime) ResolveSolarAnnual(int month, int day, DateOnly today)
    {
        for (int year = today.Year; year <= today.Year + 8; year++)
        {
            int clampedDay = Math.Min(day, DateTime.DaysInMonth(year, month));
            var candidate = new DateOnly(year, month, clampedDay);
            if (candidate >= today)
            {
                return (candidate, candidate.ToDateTime(TimeOnly.MinValue));
            }
        }

        return (today, today.ToDateTime(TimeOnly.MinValue));
    }

    private static (DateOnly, DateTime) ResolveLunarAnnual(LunarAnnualRule rule, DateOnly today)
    {
        LunarDate currentLunar = ChineseLunarCalendar.FromSolar(today);
        int startYear = Math.Max(ChineseLunarCalendar.MinYear, currentLunar.Year);

        for (int lunarYear = startYear; lunarYear <= ChineseLunarCalendar.MaxYear; lunarYear++)
        {
            DateOnly? solar = TryResolveLunarDateInYear(lunarYear, rule);
            if (solar is { } candidate && candidate >= today)
            {
                return (candidate, candidate.ToDateTime(TimeOnly.MinValue));
            }
        }

        return (today, today.ToDateTime(TimeOnly.MinValue));
    }

    private static DateOnly? TryResolveLunarDateInYear(int lunarYear, LunarAnnualRule rule)
    {
        bool useLeap = rule.IsLeapMonth && ChineseLunarCalendar.GetLeapMonth(lunarYear) == rule.LunarMonth;
        if (rule.IsLeapMonth && !useLeap && rule.LeapPolicy == LunarLeapMonthPolicy.StrictLeapMonth)
        {
            return null;
        }

        int monthDays = useLeap
            ? ChineseLunarCalendar.GetLeapMonthDays(lunarYear)
            : ChineseLunarCalendar.GetMonthDays(lunarYear, rule.LunarMonth);

        int clampedDay = Math.Min(rule.LunarDay, monthDays);
        return ChineseLunarCalendar.TryToSolar(lunarYear, rule.LunarMonth, clampedDay, useLeap);
    }

    private static (DateOnly, DateTime) ResolveMonthly(int dayOfMonth, DateOnly today)
    {
        for (int offset = 0; offset <= 2; offset++)
        {
            DateOnly monthBase = new DateOnly(today.Year, today.Month, 1).AddMonths(offset);
            int clampedDay = Math.Min(dayOfMonth, DateTime.DaysInMonth(monthBase.Year, monthBase.Month));
            var candidate = new DateOnly(monthBase.Year, monthBase.Month, clampedDay);
            if (candidate >= today)
            {
                return (candidate, candidate.ToDateTime(TimeOnly.MinValue));
            }
        }

        return (today, today.ToDateTime(TimeOnly.MinValue));
    }

    private static (DateOnly, DateTime) ResolveWeekly(DayOfWeek targetDay, DateOnly today)
    {
        int diff = ((int)targetDay - (int)today.DayOfWeek + 7) % 7;
        DateOnly candidate = today.AddDays(diff);
        return (candidate, candidate.ToDateTime(TimeOnly.MinValue));
    }

    private static double ComputeProgressRatio(CountdownItem ev, DateOnly today, DateOnly targetDate)
    {
        DateOnly startDate = ev.CycleAnchorDate ?? DateOnly.FromDateTime(ev.CreatedAtUtc.LocalDateTime);
        if (startDate >= targetDate)
        {
            startDate = ev.Rule switch
            {
                WeeklyRule => targetDate.AddDays(-7),
                MonthlyRule => targetDate.AddMonths(-1),
                SolarAnnualRule or LunarAnnualRule => targetDate.AddYears(-1),
                _ => targetDate.AddDays(-30)
            };
        }

        int totalSpan = Math.Max(1, targetDate.DayNumber - startDate.DayNumber);
        int elapsed = Math.Clamp(today.DayNumber - startDate.DayNumber, 0, totalSpan);
        return (double)elapsed / totalSpan;
    }

    private static string FormatSecondaryDate(DateOnly targetDate)
    {
        if (targetDate.Year is >= ChineseLunarCalendar.MinYear and <= ChineseLunarCalendar.MaxYear)
        {
            try
            {
                LunarDate lunar = ChineseLunarCalendar.FromSolar(targetDate);
                return $"{targetDate:yyyy-MM-dd} · 农历{lunar.FormatChinese()}";
            }
            catch
            {
                // Fallback for edge date < 1900-01-31
            }
        }

        return $"{targetDate:yyyy-MM-dd}";
    }

    public static List<CountdownItem> ReorderByVisibleIndices(
        IReadOnlyList<CountdownItem> events,
        IReadOnlyList<Guid> visibleEventIds,
        Guid draggedEventId,
        int targetVisibleIndex)
    {
        int fromVisIdx = -1;
        for (int i = 0; i < visibleEventIds.Count; i++)
        {
            if (visibleEventIds[i] == draggedEventId)
            {
                fromVisIdx = i;
                break;
            }
        }

        List<CountdownItem> ordered = events.OrderBy(e => e.SortOrder).ThenBy(e => e.CreatedAtUtc).ToList();
        if (fromVisIdx < 0 || visibleEventIds.Count < 2)
        {
            return ordered;
        }

        int clampedTargetVis = Math.Clamp(targetVisibleIndex, 0, visibleEventIds.Count - 1);
        if (clampedTargetVis == fromVisIdx)
        {
            return ordered;
        }

        Guid targetNeighborId = visibleEventIds[clampedTargetVis];
        int fromIdx = ordered.FindIndex(e => e.Id == draggedEventId);
        int toIdx = ordered.FindIndex(e => e.Id == targetNeighborId);
        if (fromIdx < 0 || toIdx < 0 || fromIdx == toIdx)
        {
            return ordered;
        }

        CountdownItem moved = ordered[fromIdx];
        ordered.RemoveAt(fromIdx);
        ordered.Insert(toIdx, moved);

        for (int i = 0; i < ordered.Count; i++)
        {
            ordered[i] = ordered[i] with { SortOrder = i };
        }

        return ordered;
    }
}
