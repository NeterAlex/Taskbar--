using System.Globalization;
using TaskbarCountdown.Core.Calendar;
using TaskbarCountdown.Core.Layout;
using TaskbarCountdown.Core.Models;
using TaskbarCountdown.Core.Scheduling;
using TaskbarCountdown.Core.Storage;
using Xunit;

namespace TaskbarCountdown.Core.Tests;

public sealed class ChineseLunarCalendarTests
{
    [Fact]
    public void PureTableLunarCalendarMatchesBclChineseLunisolarCalendarAcross150Years()
    {
        var bcl = new ChineseLunisolarCalendar();
        var start = new DateOnly(1901, 2, 19);
        var end = new DateOnly(2100, 12, 31);

        for (DateOnly solar = start; solar <= end; solar = solar.AddDays(1))
        {
            DateTime dt = solar.ToDateTime(TimeOnly.MinValue);
            int bclYear = bcl.GetYear(dt);
            int bclRawMonth = bcl.GetMonth(dt);
            int bclLeapRaw = bcl.GetLeapMonth(bclYear); // e.g. 7 means leap month after month 6
            int bclDay = bcl.GetDayOfMonth(dt);

            bool bclIsLeap = bclLeapRaw > 0 && bclRawMonth == bclLeapRaw;
            int bclMonth = bclLeapRaw > 0 && bclRawMonth >= bclLeapRaw ? bclRawMonth - 1 : bclRawMonth;

            LunarDate custom = ChineseLunarCalendar.FromSolar(solar);

            Assert.True(
                bclYear == custom.Year && bclMonth == custom.Month && bclIsLeap == custom.IsLeapMonth && bclDay == custom.Day,
                $"Mismatch on {solar:yyyy-MM-dd}: BCL=({bclYear}-{bclMonth}{(bclIsLeap ? "L" : "")}-{bclDay}, rawLeap={bclLeapRaw}), Custom=({custom.Year}-{custom.Month}{(custom.IsLeapMonth ? "L" : "")}-{custom.Day})");

            DateOnly? roundTrip = ChineseLunarCalendar.TryToSolar(custom.Year, custom.Month, custom.Day, custom.IsLeapMonth);
            Assert.Equal(solar, roundTrip);
        }
    }

    [Fact]
    public void FormatChineseKnownDatesFormatsCorrectly()
    {
        // 2025-01-29 is Lunar 2025-01-01 (Spring Festival)
        LunarDate spring2025 = ChineseLunarCalendar.FromSolar(new DateOnly(2025, 1, 29));
        Assert.Equal(2025, spring2025.Year);
        Assert.Equal(1, spring2025.Month);
        Assert.Equal(1, spring2025.Day);
        Assert.False(spring2025.IsLeapMonth);
        Assert.Equal("正月初一", spring2025.FormatChinese());

        // 2025 has leap 6th month (闰六月)
        Assert.Equal(6, ChineseLunarCalendar.GetLeapMonth(2025));
    }
}

public sealed class CountdownCalculatorTests
{
    [Fact]
    public void EvaluateOnceRuleHandlesUpcomingTodayAndOverdue()
    {
        var item = new CountdownItem
        {
            Title = "Release",
            Rule = new OnceRule(new DateOnly(2026, 12, 5)),
            WarningDaysThreshold = 3
        };

        Assert.True(CountdownCalculator.Evaluate(item, new DateTime(2026, 12, 3, 10, 0, 0)) is UpcomingCountdown upcoming);
        if (CountdownCalculator.Evaluate(item, new DateTime(2026, 12, 3, 10, 0, 0)) is UpcomingCountdown u)
        {
            Assert.Equal(2, u.RemainingValue);
            Assert.Equal(UrgencyLevel.Warning, u.Urgency);
        }

        var todayEval = CountdownCalculator.Evaluate(item, new DateTime(2026, 12, 5, 9, 30, 0));
        Assert.True(todayEval is TodayCountdown);
        if (todayEval is TodayCountdown t)
        {
            Assert.Equal(new DateOnly(2026, 12, 5), t.TargetDate);
        }

        var overdueEval = CountdownCalculator.Evaluate(item, new DateTime(2026, 12, 8, 8, 0, 0));
        Assert.True(overdueEval is OverdueCountdown);
        if (overdueEval is OverdueCountdown o)
        {
            Assert.Equal(3, o.ElapsedDays);
        }
    }

    [Fact]
    public void EvaluateWorkdaysOnlyAccountsForStatutoryHolidaysAndAdjustedWorkdays()
    {
        var holidays = new HolidayCalendarConfig
        {
            StatutoryHolidays = [new DateOnly(2026, 12, 4)], // Friday is holiday
            AdjustedWorkdays = [new DateOnly(2026, 12, 5)]   // Saturday is adjusted workday
        };
        var calendar = new WorkdayCalendar(holidays);
        var item = new CountdownItem
        {
            Title = "Milestone",
            Rule = new OnceRule(new DateOnly(2026, 12, 7)), // Monday
            DisplayMode = CountdownDisplayMode.WorkdaysOnly
        };

        // From Wed 2026-12-02 to Mon 2026-12-07:
        // Thu 12-03 (work), Fri 12-04 (holiday), Sat 12-05 (adj work), Sun 12-06 (off), Mon 12-07 (work) => 3 workdays
        var eval = CountdownCalculator.Evaluate(item, new DateTime(2026, 12, 2, 14, 0, 0), calendar);
        Assert.True(eval is UpcomingCountdown);
        if (eval is UpcomingCountdown result)
        {
            Assert.Equal(3, result.RemainingValue);
            Assert.Equal("工作日", result.UnitLabel);
        }
    }

    [Fact]
    public void EvaluateSolarAnnualFeb29ClampsGracefullyInNonLeapYears()
    {
        var item = new CountdownItem
        {
            Title = "Leap Day",
            Rule = new SolarAnnualRule(2, 29)
        };

        var eval = CountdownCalculator.Evaluate(item, new DateTime(2026, 11, 30, 12, 0, 0));
        Assert.True(eval is UpcomingCountdown);
        if (eval is UpcomingCountdown result)
        {
            Assert.Equal(new DateOnly(2027, 2, 28), result.TargetDate);
        }
    }

    [Fact]
    public void EvaluateLunarAnnualLeapMonthSupportsFallbackAndStrictPolicy()
    {
        var fallbackItem = new CountdownItem
        {
            Title = "Leap 6th Fallback",
            Rule = new LunarAnnualRule(6, 15, IsLeapMonth: true, LunarLeapMonthPolicy.FallbackToRegularMonth)
        };
        var strictItem = new CountdownItem
        {
            Title = "Leap 6th Strict",
            Rule = new LunarAnnualRule(6, 15, IsLeapMonth: true, LunarLeapMonthPolicy.StrictLeapMonth)
        };

        // 2026 has no leap 6th month; next leap 6th month after 2025 is 2036 (or later)
        var fallbackEval = CountdownCalculator.Evaluate(fallbackItem, new DateTime(2026, 1, 1, 0, 0, 0));
        var strictEval = CountdownCalculator.Evaluate(strictItem, new DateTime(2026, 1, 1, 0, 0, 0));

        Assert.True(fallbackEval is UpcomingCountdown);
        Assert.True(strictEval is UpcomingCountdown);
        if (fallbackEval is UpcomingCountdown fallback && strictEval is UpcomingCountdown strict)
        {
            Assert.Equal(2026, fallback.TargetDate.Year);
            Assert.True(strict.TargetDate.Year > 2026);
            Assert.Equal(6, ChineseLunarCalendar.FromSolar(strict.TargetDate).Month);
            Assert.True(ChineseLunarCalendar.FromSolar(strict.TargetDate).IsLeapMonth);
        }
    }

    [Fact]
    public void EvaluateOnceRuleWithTargetTimeAndHideAfterTargetBehavior()
    {
        var item = new CountdownItem
        {
            Title = "Deadline",
            Rule = new OnceRule(new DateOnly(2027, 5, 1), new TimeOnly(18, 30)),
            DisplayMode = CountdownDisplayMode.ExactHoursMinutes,
            OverdueBehavior = OverdueBehavior.HideAfterTarget
        };

        var todayEval = CountdownCalculator.Evaluate(item, new DateTime(2027, 5, 1, 15, 50, 0));
        Assert.True(todayEval is TodayCountdown);
        if (todayEval is TodayCountdown today)
        {
            Assert.Equal(TimeSpan.FromMinutes(160), today.RemainingTimeSpan);
        }

        var hiddenEval = CountdownCalculator.Evaluate(item, new DateTime(2027, 5, 2, 9, 0, 0));
        Assert.True(hiddenEval is ArchivedCountdown);
    }

    [Fact]
    public void EvaluateCountUpAsAnniversaryMarksPositiveCountUpWithoutRedOverdue()
    {
        var item = new CountdownItem
        {
            Title = "Anniversary",
            Rule = new OnceRule(new DateOnly(2026, 1, 1)),
            OverdueBehavior = OverdueBehavior.CountUpAsAnniversary
        };

        var eval = CountdownCalculator.Evaluate(item, new DateTime(2026, 4, 11, 10, 0, 0));
        Assert.True(eval is OverdueCountdown);
        if (eval is OverdueCountdown countUp)
        {
            Assert.Equal(100, countUp.ElapsedDays);
            Assert.True(countUp.IsPositiveAnniversary);
        }
    }
}

public sealed class BuiltInHolidayPresetsTests
{
    [Fact]
    public void Default2027HolidaysAndWorkdaysEvaluateCorrectly()
    {
        HolidayCalendarConfig config = BuiltInHolidayPresets.GetDefaultHolidayConfig();
        var calendar = new WorkdayCalendar(config);

        Assert.False(calendar.IsWorkday(new DateOnly(2027, 1, 1)));
        Assert.True(calendar.IsWorkday(new DateOnly(2027, 1, 31))); // Adjusted Sunday workday
        Assert.False(calendar.IsWorkday(new DateOnly(2027, 2, 8))); // Spring Festival
        Assert.True(calendar.IsWorkday(new DateOnly(2027, 5, 8)));  // May Day adjusted Saturday
    }

    [Fact]
    public void MergeIntoPreservesCustomEntriesWithoutDuplicates()
    {
        var customDate = new DateOnly(2027, 11, 11);
        var existing = new HolidayCalendarConfig
        {
            StatutoryHolidays = [customDate, new DateOnly(2027, 1, 1)],
            AdjustedWorkdays = [new DateOnly(2027, 11, 14)]
        };

        HolidayCalendarConfig merged = BuiltInHolidayPresets.MergeInto(existing);
        Assert.Contains(customDate, merged.StatutoryHolidays);
        Assert.Contains(new DateOnly(2027, 11, 14), merged.AdjustedWorkdays);
        Assert.Equal(merged.StatutoryHolidays.Distinct().Count(), merged.StatutoryHolidays.Count);
    }
}

public sealed class AppDataStoreTests
{
    [Fact]
    public void SaveLoadAndBackupImportRoundTripsCleanly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "TaskbarCountdownTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new AppDataStore(tempDir);
            var now = new DateTime(2026, 11, 30, 18, 0, 0);
            AppStateDocument initial = store.LoadOrCreateDefault(now);

            Assert.Equal(3, initial.Events.Count);
            Assert.NotEmpty(initial.Holidays.StatutoryHolidays);
            Assert.Equal(BackdropMode.Mica, initial.Settings.Backdrop);
            Assert.True(File.Exists(store.StateFilePath));

            string zstPath = Path.Combine(tempDir, "backup.tpp.zst");
            AppDataStore.ExportCompressedBackup(initial, zstPath);
            Assert.True(File.Exists(zstPath));

            AppStateDocument? restoredZst = AppDataStore.ImportBackupAnyFormat(zstPath);
            Assert.NotNull(restoredZst);
            Assert.Equal(initial.Events.Count, restoredZst.Events.Count);
            Assert.Equal(initial.Events[1].Title, restoredZst.Events[1].Title);
            Assert.Equal(DockAnchor.TaskbarLeft, restoredZst.Settings.Anchor);
            Assert.Equal(BackdropMode.Mica, restoredZst.Settings.Backdrop);

            AppStateDocument acrylicDoc = initial with { Settings = initial.Settings with { Backdrop = BackdropMode.Acrylic } };
            string plainJsonPath = Path.Combine(tempDir, "backup.json");
            AppDataStore.ExportAnyFormat(acrylicDoc, plainJsonPath);
            AppStateDocument? restoredJson = AppDataStore.ImportBackupAnyFormat(plainJsonPath);
            Assert.NotNull(restoredJson);
            Assert.Equal(initial.Events.Count, restoredJson.Events.Count);
            Assert.Equal(BackdropMode.Acrylic, restoredJson.Settings.Backdrop);

            // Verify SchemaVersion 1 migrates cleanly to V5 defaults (Mica) & 2027 holidays (ignoring legacy fields)
            string legacyJson = """{"schemaVersion":1,"settings":{"anchor":0,"compatibilityTopMostMode":false},"events":[]}""";
            File.WriteAllText(store.StateFilePath, legacyJson);
            AppStateDocument migrated = store.LoadOrCreateDefault(now);
            Assert.Equal(5, migrated.SchemaVersion);
            Assert.Equal(DockAnchor.TaskbarLeft, migrated.Settings.Anchor);
            Assert.Equal(BackdropMode.Mica, migrated.Settings.Backdrop);
            Assert.True(migrated.Settings.EnableGlobalHotkey);
            Assert.True(migrated.Settings.EnableHoverTooltip);
            Assert.NotEmpty(migrated.Holidays.StatutoryHolidays);

            // Verify SchemaVersion 4 explicit Solid backdrop is preserved on V5 migration
            AppStateDocument solidV4 = initial with
            {
                SchemaVersion = 4,
                Settings = initial.Settings with { Backdrop = BackdropMode.Solid }
            };
            store.Save(solidV4);
            AppStateDocument migratedSolid = store.LoadOrCreateDefault(now);
            Assert.Equal(5, migratedSolid.SchemaVersion);
            Assert.Equal(BackdropMode.Solid, migratedSolid.Settings.Backdrop);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}

public sealed class EventReorderTests
{
    [Fact]
    public void ReorderByVisibleIndicesMovesDownUpAndPreservesArchivedItems()
    {
        var idA = Guid.NewGuid();
        var idArchived = Guid.NewGuid();
        var idB = Guid.NewGuid();
        var idC = Guid.NewGuid();

        var events = new List<CountdownItem>
        {
            new() { Id = idA, Title = "A", SortOrder = 0, Rule = new SolarAnnualRule(1, 1) },
            new() { Id = idArchived, Title = "Archived", SortOrder = 1, Rule = new OnceRule(new DateOnly(2020, 1, 1)), OverdueBehavior = OverdueBehavior.HideAfterTarget },
            new() { Id = idB, Title = "B", SortOrder = 2, Rule = new SolarAnnualRule(2, 1) },
            new() { Id = idC, Title = "C", SortOrder = 3, Rule = new SolarAnnualRule(3, 1) }
        };

        Guid[] visible = [idA, idB, idC];

        // Move A from visible index 0 -> 2 (to bottom)
        List<CountdownItem> movedDown = CountdownCalculator.ReorderByVisibleIndices(events, visible, idA, 2);
        Assert.Equal([idArchived, idB, idC, idA], movedDown.Select(e => e.Id).ToArray());
        Assert.Equal([0, 1, 2, 3], movedDown.Select(e => e.SortOrder).ToArray());

        // Move C from new visible index 1 -> 0 (to top)
        Guid[] visibleAfterDown = [idB, idC, idA];
        List<CountdownItem> movedUp = CountdownCalculator.ReorderByVisibleIndices(movedDown, visibleAfterDown, idC, 0);
        Assert.Equal([idArchived, idC, idB, idA], movedUp.Select(e => e.Id).ToArray());
        Assert.Equal([0, 1, 2, 3], movedUp.Select(e => e.SortOrder).ToArray());
    }
}
