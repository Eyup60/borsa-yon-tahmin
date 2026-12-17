using System.Globalization;
using System.Text.RegularExpressions;

namespace BorsaTahmin.ML.Sentiment;

public static partial class TextPreprocessor
{
    private static readonly CultureInfo TrCulture = new("tr-TR");

    // Türkçe stopword listesi (NLP-01)
    // DİKKAT: "değil", "yok", "olmadı", "etmedi" gibi olumsuzluk bildiren kelimeler bilerek listede yoktur ve korunur.
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "ve", "veya", "ya", "da", "de", "ile", "ki", "mi", "mu", "mı", "mü",
        "bir", "bu", "şu", "o", "her", "bazı", "tüm", "bütün", "diğer",
        "için", "gibi", "göre", "kadar", "olarak", "daha", "en", "çok", "az",
        "hem", "ise", "ama", "fakat", "lakin", "ancak", "çünkü", "yani",
        "kendi", "olan", "oldu", "olacak", "olan", "olmuş", "tarafından",
        "sonra", "önce", "üzerine", "hakkında", "arasında", "doğru", "karşı",
        "aynı", "yine", "tekrar", "sadece", "yalnız", "artık", "henüz",
        "ne", "neden", "nasıl", "niçin", "kim", "hangi", "nereye", "nerede",
        "ben", "sen", "biz", "siz", "onlar", "bunun", "şunun", "onun",
        "var", "dahi", "bile", "eğer", "diye", "dolayı", "rağmen"
    };

    // Olumsuzluk bildiren ve kesinlikle korunması gereken kelimeler (stopword listesine yanlışlıkla girse bile korunur)
    private static readonly HashSet<string> NegationWords = new(StringComparer.Ordinal)
    {
        "değil", "yok", "olmadı", "olmayacak", "olmaz", "etmedi", "vermedi", "düşmedi", "artmadı", "hayır", "hiç"
    };

    public static string Preprocess(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        // 1. Türkçe kültüre uygun küçük harfe çevirme ("İŞLEM" -> "işlem", "IŞIK" -> "ışık")
        var text = input.ToLower(TrCulture);

        // 2. HTML/URL gürültüsünü temizle
        text = UrlRegex().Replace(text, " ");

        // 3. Harfler, rakamlar, '%' işareti ve boşluk dışındaki noktalama işaretlerini temizle (NLP-01: % korunur)
        text = NonAllowedCharsRegex().Replace(text, " ");

        // 4. '%' işaretinden sonra gelen rakamlardan önce boşluk varsa birleştir (isteğe bağlı okunabilirlik)
        text = WhitespaceRegex().Replace(text, " ").Trim();

        if (string.IsNullOrEmpty(text))
            return string.Empty;

        // 5. Tokenize et, stopword'leri çıkar ama olumsuzluk kelimelerini koru
        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var filtered = new List<string>(tokens.Length);

        foreach (var token in tokens)
        {
            if (NegationWords.Contains(token) || !StopWords.Contains(token))
            {
                filtered.Add(token);
            }
        }

        return string.Join(' ', filtered);
    }

    [GeneratedRegex(@"https?://\S+|www\.\S+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"[^\p{L}\p{N}%\s]")]
    private static partial Regex NonAllowedCharsRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
