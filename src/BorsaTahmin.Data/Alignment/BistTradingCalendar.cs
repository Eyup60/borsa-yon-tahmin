namespace BorsaTahmin.Data.Alignment;

/// <summary>
/// Borsa İstanbul işlem günü takvimi ve haber zamanı hizalama (VR-07).
/// 18:00 sonrası, hafta sonları ve Türkiye resmî/dini tatilleri bir sonraki işlem gününe kaydırılır.
/// </summary>
public static class BistTradingCalendar
{
    private static readonly TimeOnly MarketCloseCutOff = new(18, 0);

    // Sabit Türkiye resmî tatilleri (Ay, Gün)
    private static readonly HashSet<(int Month, int Day)> FixedHolidays =
    [
        (1, 1),   // Yılbaşı
        (4, 23),  // Ulusal Egemenlik ve Çocuk Bayramı
        (5, 1),   // Emek ve Dayanışma Günü
        (5, 19),  // Atatürk'ü Anma, Gençlik ve Spor Bayramı
        (7, 15),  // Demokrasi ve Millî Birlik Günü
        (8, 30),  // Zafer Bayramı
        (10, 29), // Cumhuriyet Bayramı
    ];

    // Ramazan ve Kurban Bayramı tatil günleri (2024–2027)
    private static readonly HashSet<DateOnly> VariableHolidays =
    [
        // 2024
        new(2024, 4, 10), new(2024, 4, 11), new(2024, 4, 12),
        new(2024, 6, 16), new(2024, 6, 17), new(2024, 6, 18), new(2024, 6, 19),
        // 2025
        new(2025, 3, 30), new(2025, 3, 31), new(2025, 4, 1),
        new(2025, 6, 6), new(2025, 6, 7), new(2025, 6, 8), new(2025, 6, 9),
        // 2026
        new(2026, 3, 20), new(2026, 3, 21), new(2026, 3, 22),
        new(2026, 5, 27), new(2026, 5, 28), new(2026, 5, 29), new(2026, 5, 30),
        // 2027
        new(2027, 3, 9), new(2027, 3, 10), new(2027, 3, 11),
        new(2027, 5, 16), new(2027, 5, 17), new(2027, 5, 18), new(2027, 5, 19),
    ];

    public static bool IsTradingDay(DateOnly date)
    {
        if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            return false;
        }

        if (FixedHolidays.Contains((date.Month, date.Day)))
        {
            return false;
        }

        return !VariableHolidays.Contains(date);
    }

    public static DateOnly NextTradingDay(DateOnly date)
    {
        var current = date;
        while (!IsTradingDay(current))
        {
            current = current.AddDays(1);
        }

        return current;
    }

    public static DateOnly PreviousTradingDay(DateOnly date)
    {
        var current = date.AddDays(-1);
        while (!IsTradingDay(current))
        {
            current = current.AddDays(-1);
        }

        return current;
    }

    /// <summary>
    /// Türkiye saatiyle (UTC+3) verilen yayın zamanını etki ettiği BIST işlem gününe hizalar.
    /// </summary>
    /// <param name="cutoff">Kesim saati; verilmezse 18:00 (ayar: AppOptions.NewsCutoffTime).</param>
    public static DateOnly AlignNewsPublishTime(DateTime publishTimeTr, TimeOnly? cutoff = null)
    {
        var day = DateOnly.FromDateTime(publishTimeTr);
        var time = TimeOnly.FromDateTime(publishTimeTr);

        if (time >= (cutoff ?? MarketCloseCutOff))
        {
            day = day.AddDays(1);
        }

        return NextTradingDay(day);
    }
}
