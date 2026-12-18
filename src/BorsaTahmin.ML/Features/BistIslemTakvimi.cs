using CoreCalendar = BorsaTahmin.Core.Calendar.BistTradingCalendar;

namespace BorsaTahmin.ML.Features;

/// <summary>
/// Borsa İstanbul işlem günü takvimi (VR-08, ZS-06, UC-3).
/// Ortak takvim çekirdeğini (<see cref="CoreCalendar"/>) ML katmanına sunar.
/// </summary>
public static class BistIslemTakvimi
{
    public static bool IsTradingDay(DateOnly date, IReadOnlySet<DateOnly>? xu100TradingDays = null) =>
        CoreCalendar.IsTradingDay(date, xu100TradingDays);

    /// <summary>Verilen işlem gününden sonraki ilk BIST işlem gününü döndürür (Cuma -> Pazartesi).</summary>
    public static DateOnly ErtesiIslemGunu(DateOnly islemGunu, IReadOnlySet<DateOnly>? xu100TradingDays = null) =>
        CoreCalendar.ErtesiIslemGunu(islemGunu, xu100TradingDays);
}
