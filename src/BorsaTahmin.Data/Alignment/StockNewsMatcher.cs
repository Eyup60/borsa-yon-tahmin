using System.Globalization;
using System.Text.RegularExpressions;
using BorsaTahmin.Core.Options;

namespace BorsaTahmin.Data.Alignment;

/// <summary>
/// Haber başlığında geçen şirket adı veya BIST kodundan ilgili hisse sembolünü bulur (VR-06).
/// Eşleşme yoksa piyasa geneli haber olarak null döndürür.
/// </summary>
public sealed class StockNewsMatcher
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private readonly List<(Regex Pattern, string Symbol)> _rules;

    public StockNewsMatcher(IEnumerable<StockOption> stocks)
    {
        _rules = stocks
            .Where(s => !s.IsIndex)
            .SelectMany(s => new[] { s.Symbol, s.Name }
                .Concat(s.Aliases)
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Select(a => (Term: a.Trim(), s.Symbol)))
            .DistinctBy(x => x.Term.ToLower(Turkish))
            .OrderByDescending(x => x.Term.Length)
            .Select(x => (
                new Regex($@"\b{Regex.Escape(x.Term)}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
                x.Symbol))
            .ToList();
    }

    public string? MatchSymbol(string headline)
    {
        if (string.IsNullOrWhiteSpace(headline))
        {
            return null;
        }

        foreach (var (pattern, symbol) in _rules)
        {
            if (pattern.IsMatch(headline))
            {
                return symbol;
            }
        }

        return null;
    }
}
