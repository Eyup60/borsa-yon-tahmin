using CoreCalendar = BorsaTahmin.Core.Calendar.BistTradingCalendar;

namespace BorsaTahmin.Data.Alignment;

/// <summary>
/// Borsa İstanbul işlem günü takvimi ve haber zamanı hizalama (VR-07, VR-08).
/// Ortak takvim çekirdeğini (<see cref="CoreCalendar"/>) Data katmanına sunar.
/// </summary>
public static class BistTradingCalendar
{
    public static bool IsTradingDay(DateOnly date, IReadOnlySet<DateOnly>? xu100TradingDays = null) =>
        CoreCalendar.IsTradingDay(date, xu100TradingDays);

    public static DateOnly NextTradingDay(DateOnly date, IReadOnlySet<DateOnly>? xu100TradingDays = null) =>
        CoreCalendar.NextTradingDay(date, xu100TradingDays);

    public static DateOnly PreviousTradingDay(DateOnly date, IReadOnlySet<DateOnly>? xu100TradingDays = null) =>
        CoreCalendar.PreviousTradingDay(date, xu100TradingDays);

    /// <summary>
    /// Türkiye saatiyle (UTC+3) verilen yayın zamanını etki ettiği BIST işlem gününe hizalar.
    /// </summary>
    /// <param name="cutoff">Kesim saati; verilmezse 18:00 (ayar: AppOptions.NewsCutoffTime).</param>
    public static DateOnly AlignNewsPublishTime(
        DateTime publishTimeTr,
        TimeOnly? cutoff = null,
        IReadOnlySet<DateOnly>? xu100TradingDays = null) =>
        CoreCalendar.AlignNewsPublishTime(publishTimeTr, cutoff, xu100TradingDays);
}
