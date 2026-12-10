using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BorsaTahmin.ML.Sentiment;

/// <summary>Türkçe finansal haber başlıkları için metin ön işleme (NLP-01).</summary>
public static partial class TextPreprocessor
{
    private static readonly CultureInfo TrCulture = new("tr-TR");

    [GeneratedRegex(@"[^\p{L}\p{N}\s]", RegexOptions.Compiled)]
    private static partial Regex NoktalamaRegex();

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex BoslukRegex();

    public static string Temizle(string? metin)
    {
        if (string.IsNullOrWhiteSpace(metin))
            return string.Empty;

        // 1. Türkçe kültürüne uygun küçük harfe çevir (İ -> i, I -> ı)
        string kucuk = metin.ToLower(TrCulture);

        // 2. Harf ve rakam dışındaki noktalama/sembolleri boşlukla değiştir
        string noktalamaTemiz = NoktalamaRegex().Replace(kucuk, " ");

        // 3. Ardışık boşlukları tek boşluğa indir ve kenarları kırp
        return BoslukRegex().Replace(noktalamaTemiz, " ").Trim();
    }
}