using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BorsaTahmin.Core.Options;

namespace BorsaTahmin.Data.Alignment;

/// <summary>
/// Haber başlığında geçen şirket adı, takma ad veya BIST kodundan ilgili hisse sembolünü bulur (VR-06).
/// Türkçe büyük/küçük harf ve çekim eklerini tolere eder; eşleşme yoksa null (piyasa geneli) döndürür.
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
                .Select(a => (Term: Normalize(a), s.Symbol)))
            .Where(x => x.Term.Length >= 3)
            .DistinctBy(x => x.Term)
            .OrderByDescending(x => x.Term.Length)
            .Select(x => (
                new Regex($@"(?<![a-z0-9]){Regex.Escape(x.Term)}(?:'|\b|[a-z]*)", RegexOptions.CultureInvariant),
                x.Symbol))
            .ToList();
    }

    public string? MatchSymbol(string headline)
    {
        if (string.IsNullOrWhiteSpace(headline))
        {
            return null;
        }

        var normalized = Normalize(headline);
        foreach (var (pattern, symbol) in _rules)
        {
            if (pattern.IsMatch(normalized))
            {
                return symbol;
            }
        }

        return null;
    }

    internal static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormC).ToLower(Turkish))
        {
            switch (c)
            {
                case '\'' or '’' or '‘' or '`' or '´' or '\u0307':
                    break;
                case 'ç': sb.Append('c'); break;
                case 'ğ': sb.Append('g'); break;
                case 'ı' or 'î': sb.Append('i'); break;
                case 'ö': sb.Append('o'); break;
                case 'ş': sb.Append('s'); break;
                case 'ü' or 'û': sb.Append('u'); break;
                case 'â': sb.Append('a'); break;
                default: sb.Append(char.IsLetterOrDigit(c) ? c : ' '); break;
            }
        }

        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }
}
