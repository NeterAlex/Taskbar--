namespace TaskbarCountdown.Core.Calendar;

public readonly record struct LunarDate(int Year, int Month, int Day, bool IsLeapMonth)
{
    public string FormatChinese()
    {
        string monthName = Month switch
        {
            1 => "正月",
            2 => "二月",
            3 => "三月",
            4 => "四月",
            5 => "五月",
            6 => "六月",
            7 => "七月",
            8 => "八月",
            9 => "九月",
            10 => "十月",
            11 => "冬月",
            12 => "腊月",
            _ => $"{Month}月"
        };

        string dayName = Day switch
        {
            10 => "初十",
            20 => "二十",
            30 => "三十",
            _ => (Day / 10, Day % 10) switch
            {
                (0, var d) => $"初{Digit(d)}",
                (1, var d) => $"十{Digit(d)}",
                (2, var d) => $"廿{Digit(d)}",
                _ => $"{Day}"
            }
        };

        return $"{(IsLeapMonth ? "闰" : "")}{monthName}{dayName}";
    }

    private static string Digit(int d) => d switch
    {
        1 => "一",
        2 => "二",
        3 => "三",
        4 => "四",
        5 => "五",
        6 => "六",
        7 => "七",
        8 => "八",
        9 => "九",
        _ => ""
    };
}

/// <summary>
/// Pure table-driven Chinese Lunar Calendar (1900-2100), zero globalization/ICU dependencies for minimal NativeAOT size.
/// </summary>
public static class ChineseLunarCalendar
{
    public const int MinYear = 1900;
    public const int MaxYear = 2100;

    private static readonly DateOnly SolarBaseDate = new(1900, 1, 31); // Lunar 1900-01-01

    // Standard bit-packed 1900..2100 lunar year table:
    // bits 0..3: leap month (0 if none, 1..12)
    // bits 4..15: 12 regular months (bit 15 = Month 1, bit 4 = Month 12; 1 = 30 days, 0 = 29 days)
    // bit 16: leap month days (1 = 30 days, 0 = 29 days)
    private static readonly uint[] LunarInfo =
    [
        0x04bd8,                                                                                   // 1900
        0x04ae0, 0x0a570, 0x054d5, 0x0d260, 0x0d950, 0x16554, 0x056a0, 0x09ad0, 0x055d2, 0x04ae0, // 1901-1910
        0x0a5b6, 0x0a4d0, 0x0d250, 0x1d255, 0x0b540, 0x0d6a0, 0x0ada2, 0x095b0, 0x14977, 0x04970, // 1911-1920
        0x0a4b0, 0x0b4b5, 0x06a50, 0x06d40, 0x1ab54, 0x02b60, 0x09570, 0x052f2, 0x04970, 0x06566, // 1921-1930
        0x0d4a0, 0x0ea50, 0x16a95, 0x05ad0, 0x02b60, 0x186e3, 0x092e0, 0x1c8d7, 0x0c950, 0x0d4a0, // 1931-1940
        0x1d8a6, 0x0b550, 0x056a0, 0x1a5b4, 0x025d0, 0x092d0, 0x0d2b2, 0x0a950, 0x0b557, 0x06ca0, // 1941-1950
        0x0b550, 0x15355, 0x04da0, 0x0a5b0, 0x14573, 0x052b0, 0x0a9a8, 0x0e950, 0x06aa0, 0x0aea6, // 1951-1960
        0x0ab50, 0x04b60, 0x0aae4, 0x0a570, 0x05260, 0x0f263, 0x0d950, 0x05b57, 0x056a0, 0x096d0, // 1961-1970
        0x04dd5, 0x04ad0, 0x0a4d0, 0x0d4d4, 0x0d250, 0x0d558, 0x0b540, 0x0b6a0, 0x195a6, 0x095b0, // 1971-1980
        0x049b0, 0x0a974, 0x0a4b0, 0x0b27a, 0x06a50, 0x06d40, 0x0af46, 0x0ab60, 0x09570, 0x04af5, // 1981-1990
        0x04970, 0x064b0, 0x074a3, 0x0ea50, 0x06b58, 0x05ac0, 0x0ab60, 0x096d5, 0x092e0, 0x0c960, // 1991-2000
        0x0d954, 0x0d4a0, 0x0da50, 0x07552, 0x056a0, 0x0abb7, 0x025d0, 0x092d0, 0x0cab5, 0x0a950, // 2001-2010
        0x0b4a0, 0x0baa4, 0x0ad50, 0x055d9, 0x04ba0, 0x0a5b0, 0x15176, 0x052b0, 0x0a930, 0x07954, // 2011-2020
        0x06aa0, 0x0ad50, 0x05b52, 0x04b60, 0x0a6e6, 0x0a4e0, 0x0d260, 0x0ea65, 0x0d530, 0x05aa0, // 2021-2030
        0x076a3, 0x096d0, 0x04afb, 0x04ad0, 0x0a4d0, 0x1d0b6, 0x0d250, 0x0d520, 0x0dd45, 0x0b5a0, // 2031-2040
        0x056d0, 0x055b2, 0x049b0, 0x0a577, 0x0a4b0, 0x0aa50, 0x1b255, 0x06d20, 0x0ada0, 0x14b63, // 2041-2050
        0x09370, 0x049f8, 0x04970, 0x064b0, 0x168a6, 0x0ea50, 0x06b20, 0x1a6c4, 0x0aae0, 0x092e0, // 2051-2060
        0x0d2e3, 0x0c960, 0x0d557, 0x0d4a0, 0x0da50, 0x05d55, 0x056a0, 0x0a6d0, 0x055d4, 0x052d0, // 2061-2070
        0x0a9b8, 0x0a950, 0x0b4a0, 0x0b6a6, 0x0ad50, 0x055a0, 0x0aba4, 0x0a5b0, 0x052b0, 0x0b273, // 2071-2080
        0x06930, 0x07337, 0x06aa0, 0x0ad50, 0x14b55, 0x04b60, 0x0a570, 0x054e4, 0x0d160, 0x0e968, // 2081-2090
        0x0d520, 0x0daa0, 0x16aa6, 0x056d0, 0x04ae0, 0x0a9d4, 0x0a2d0, 0x0d150, 0x0f252, 0x0d520  // 2091-2100
    ];

    public static int GetLeapMonth(int year)
    {
        ValidateYear(year);
        return (int)(LunarInfo[year - MinYear] & 0xF);
    }

    public static int GetLeapMonthDays(int year)
    {
        int leapMonth = GetLeapMonth(year);
        if (leapMonth == 0)
        {
            return 0;
        }

        return (LunarInfo[year - MinYear] & 0x10000) != 0 ? 30 : 29;
    }

    public static int GetMonthDays(int year, int month)
    {
        ValidateYear(year);
        if (month is < 1 or > 12)
        {
            throw new ArgumentOutOfRangeException(nameof(month));
        }

        return (LunarInfo[year - MinYear] & (0x10000u >> month)) != 0 ? 30 : 29;
    }

    public static int GetYearDays(int year)
    {
        ValidateYear(year);
        uint info = LunarInfo[year - MinYear];
        int sum = 348; // 12 * 29
        for (uint mask = 0x8000; mask > 0x8; mask >>= 1)
        {
            if ((info & mask) != 0)
            {
                sum++;
            }
        }

        return sum + GetLeapMonthDays(year);
    }

    public static LunarDate FromSolar(DateOnly date)
    {
        int offset = date.DayNumber - SolarBaseDate.DayNumber;
        if (offset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(date), "Date must be >= 1900-01-31.");
        }

        int year = MinYear;
        while (year <= MaxYear)
        {
            int yearDays = GetYearDays(year);
            if (offset < yearDays)
            {
                break;
            }

            offset -= yearDays;
            year++;
        }

        if (year > MaxYear)
        {
            throw new ArgumentOutOfRangeException(nameof(date), "Date exceeds supported lunar year 2100.");
        }

        int leapMonth = GetLeapMonth(year);
        for (int month = 1; month <= 12; month++)
        {
            int monthDays = GetMonthDays(year, month);
            if (offset < monthDays)
            {
                return new LunarDate(year, month, offset + 1, false);
            }

            offset -= monthDays;

            if (month == leapMonth)
            {
                int leapDays = GetLeapMonthDays(year);
                if (offset < leapDays)
                {
                    return new LunarDate(year, month, offset + 1, true);
                }

                offset -= leapDays;
            }
        }

        throw new InvalidOperationException("Failed to convert solar date to lunar date.");
    }

    public static DateOnly? TryToSolar(int lunarYear, int lunarMonth, int lunarDay, bool isLeapMonth)
    {
        if (lunarYear is < MinYear or > MaxYear || lunarMonth is < 1 or > 12 || lunarDay < 1)
        {
            return null;
        }

        int leapMonth = GetLeapMonth(lunarYear);
        if (isLeapMonth && leapMonth != lunarMonth)
        {
            return null;
        }

        int maxDay = isLeapMonth ? GetLeapMonthDays(lunarYear) : GetMonthDays(lunarYear, lunarMonth);
        if (lunarDay > maxDay)
        {
            return null;
        }

        int totalDays = 0;
        for (int y = MinYear; y < lunarYear; y++)
        {
            totalDays += GetYearDays(y);
        }

        for (int m = 1; m < lunarMonth; m++)
        {
            totalDays += GetMonthDays(lunarYear, m);
            if (leapMonth == m)
            {
                totalDays += GetLeapMonthDays(lunarYear);
            }
        }

        if (isLeapMonth)
        {
            totalDays += GetMonthDays(lunarYear, lunarMonth);
        }

        totalDays += lunarDay - 1;
        return SolarBaseDate.AddDays(totalDays);
    }

    private static void ValidateYear(int year)
    {
        if (year is < MinYear or > MaxYear)
        {
            throw new ArgumentOutOfRangeException(nameof(year), $"Lunar year must be between {MinYear} and {MaxYear}.");
        }
    }
}
