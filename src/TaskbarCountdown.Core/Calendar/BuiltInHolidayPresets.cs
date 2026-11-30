using TaskbarCountdown.Core.Models;

namespace TaskbarCountdown.Core.Calendar;

/// <summary>
/// Built-in China State Council statutory holidays and adjusted weekend workdays.
/// </summary>
public static class BuiltInHolidayPresets
{
    public const int SupportedPresetYear = 2027;

    private static readonly DateOnly[] Holidays2027 =
    [
        // 元旦: 2027-01-01 ~ 01-03
        new(2027, 1, 1), new(2027, 1, 2), new(2027, 1, 3),
        // 春节: 2027-02-05 ~ 02-13
        new(2027, 2, 5), new(2027, 2, 6), new(2027, 2, 7),
        new(2027, 2, 8), new(2027, 2, 9), new(2027, 2, 10),
        new(2027, 2, 11), new(2027, 2, 12), new(2027, 2, 13),
        // 清明: 2027-04-03 ~ 04-05
        new(2027, 4, 3), new(2027, 4, 4), new(2027, 4, 5),
        // 劳动节: 2027-05-01 ~ 05-05
        new(2027, 5, 1), new(2027, 5, 2), new(2027, 5, 3),
        new(2027, 5, 4), new(2027, 5, 5),
        // 端午: 2027-06-09
        new(2027, 6, 9),
        // 中秋: 2027-09-15
        new(2027, 9, 15),
        // 国庆: 2027-10-01 ~ 10-07
        new(2027, 10, 1), new(2027, 10, 2), new(2027, 10, 3),
        new(2027, 10, 4), new(2027, 10, 5), new(2027, 10, 6),
        new(2027, 10, 7)
    ];

    private static readonly DateOnly[] AdjustedWorkdays2027 =
    [
        new(2027, 1, 31),
        new(2027, 2, 14),
        new(2027, 5, 8),
        new(2027, 9, 26),
        new(2027, 10, 9)
    ];

    public static HolidayCalendarConfig GetDefaultHolidayConfig() => new()
    {
        StatutoryHolidays = [.. Holidays2027],
        AdjustedWorkdays = [.. AdjustedWorkdays2027]
    };

    public static HolidayCalendarConfig MergeInto(HolidayCalendarConfig existing)
    {
        HashSet<DateOnly> holidays = [.. existing.StatutoryHolidays, .. Holidays2027];
        HashSet<DateOnly> workdays = [.. existing.AdjustedWorkdays, .. AdjustedWorkdays2027];
        return new HolidayCalendarConfig
        {
            StatutoryHolidays = [.. holidays.Order()],
            AdjustedWorkdays = [.. workdays.Order()]
        };
    }
}
