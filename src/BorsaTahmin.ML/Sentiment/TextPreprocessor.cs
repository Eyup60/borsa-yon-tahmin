using System.Globalization;
using System.Text.RegularExpressions;

namespace BorsaTahmin.ML.Sentiment;

/// <summary>Türkçe finansal haber başlıkları için metin ön işleme (NLP-01).</summary>
public static partial class TextPreprocessor
{
    private static readonly CultureInfo TrCulture = new("tr-TR");

    // Türkçe stopword listesi (NLP-01)
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "ve", "veya", "ya", "da", "de", "ile", "ki", "mi", "mu", "mı", "mü",
        "bir", "bu", "şu", "o", "her", "bazı", "tüm", "bütün", "diğer",
        "için", "gibi", "göre", "kadar", "olarak", "daha", "en", "çok", "az",
        "hem", "ise", "ama", "fakat", "lakin", "ancak", "çünkü", "yani",
        "kendi", "olan", "oldu", "olacak", "olmuş", "tarafından",
        "sonra", "önce", "üzerine", "hakkında", "arasında", "doğru", "karşı",
        "aynı", "yine", "tekrar", "sadece", "yalnız", "artık", "henüz",
        "ne", "neden", "nasıl", "niçin", "kim", "hangi", "nereye", "nerede",
        "ben", "sen", "biz", "siz", "onlar", "bunun", "şunun", "onun",
        "var", "dahi", "bile", "eğer", "diye", "dolayı", "rağmen"
    };

    // Olumsuzluk bildiren ve kesinlikle korunması gereken kelimeler (NLP-01)
    private static readonly HashSet<string> NegationWords = new(StringComparer.Ordinal)
    {
        "değil", "yok", "olmadı", "olmayacak", "olmaz", "etmedi", "vermedi", "düşmedi", "artmadı", "hayır", "hiç"
    };

    [GeneratedRegex(@"[^\p{L}\p{N}%\s]", RegexOptions.Compiled)]
    private static partial Regex NoktalamaRegex();

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex BoslukRegex();

    public static string Temizle(string? metin)
    {
        if (string.IsNullOrWhiteSpace(metin))
            return string.Empty;

        // 1. Türkçe kültürüne uygun küçük harfe çevir (İ -> i, I -> ı)
        string kucuk = metin.ToLower(TrCulture);

        // 2. Harf, rakam ve '%' dışındaki noktalama/sembolleri boşlukla değiştir (NLP-01: % korunur)
        string noktalamaTemiz = NoktalamaRegex().Replace(kucuk, " ");

        // 3. Ardışık boşlukları tek boşluğa indir ve kenarları kırp
        string sade = BoslukRegex().Replace(noktalamaTemiz, " ").Trim();

        if (string.IsNullOrEmpty(sade))
            return string.Empty;

        // 4. Stopword'leri temizle, olumsuzluk kelimelerini koru
        var kelimeler = sade.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var filtrelenmis = new List<string>(kelimeler.Length);

        foreach (var kelime in kelimeler)
        {
            if (NegationWords.Contains(kelime) || !StopWords.Contains(kelime))
            {
                filtrelenmis.Add(kelime);
            }
        }

        return string.Join(' ', filtrelenmis);
    }
}
