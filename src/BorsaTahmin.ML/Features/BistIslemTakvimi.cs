namespace BorsaTahmin.ML.Features;

/// <summary>
/// Borsa İstanbul işlem günü takvimi (ZS-06, UC-3).
/// Hafta sonları ve Türkiye resmî/dini tatillerini atlayarak ertesi işlem gününü bulur.
/// </summary>
public static class BistIslemTakvimi
{
    private static readonly HashSet<(int Month, int Day)> SabitTatiller =
    [
        (1, 1),   // Yılbaşı
        (4, 23),  // Ulusal Egemenlik ve Çocuk Bayramı
        (5, 1),   // Emek ve Dayanışma Günü
        (5, 19),  // Atatürk'ü Anma, Gençlik ve Spor Bayramı
        (7, 15),  // Demokrasi ve Millî Birlik Günü
        (8, 30),  // Zafer Bayramı
        (10, 29), // Cumhuriyet Bayramı
    ];

    private static readonly HashSet<DateOnly> DegiskenTatiller =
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
            return false;

        if (SabitTatiller.Contains((date.Month, date.Day)))
            return false;

        return !DegiskenTatiller.Contains(date);
    }

    /// <summary>Verilen işlem gününden sonraki ilk BIST işlem gününü döndürür (Cuma -> Pazartesi).</summary>
    public static DateOnly ErtesiIslemGunu(DateOnly islemGunu)
    {
        var aday = islemGunu.AddDays(1);
        while (!IsTradingDay(aday))
        {
            aday = aday.AddDays(1);
        }

        return aday;
    }
}
