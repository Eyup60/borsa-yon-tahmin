using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BorsaTahmin.Core.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.ML;
using Microsoft.ML.Trainers;

namespace BorsaTahmin.ML.Assistant;

/// <summary>
/// Asistana yazılan mesajı anlar. İki adımda çalışır:
/// <list type="number">
/// <item>Kurallar: hisse adı, grafik aralığı ve sayfa metinden bulunur; hisse ve aralık "hisse" / "aralik" kelimeleriyle
/// değiştirilir. Böylece model "THYAO'yu göster" ile "Aselsan'ı göster"i aynı cümle olarak görür.</item>
/// <item>ML.NET niyet modeli (FeaturizeText + SdcaMaximumEntropy, duygu modeliyle aynı teknik) cümlenin niyetini bulur.</item>
/// </list>
/// Model, intents.json'daki örneklerden ilk mesajda bir kez eğitilir (yaklaşık 1 saniye); .zip dosyası gerekmez.
/// İnternet, hesap veya büyük dil modeli kullanılmaz. Thread-safe'tir.
/// </summary>
public sealed partial class IntentParser
{
    /// <summary>Model bundan daha az eminse niyet <see cref="Intents.Bilinmiyor"/> sayılır.</summary>
    public const float MinConfidence = 0.35f;

    private const string ResourceName = "BorsaTahmin.ML.Assistant.intents.json";

    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private static readonly Dictionary<string, int> NumberWords = new()
    {
        ["bir"] = 1, ["iki"] = 2, ["uc"] = 3, ["dort"] = 4, ["bes"] = 5, ["alti"] = 6, ["yedi"] = 7, ["sekiz"] = 8,
        ["dokuz"] = 9, ["on"] = 10, ["on iki"] = 12, ["yirmi dort"] = 24, ["bu"] = 1, ["gecen"] = 1, ["son"] = 1,
    };

    private readonly MLContext _ml;
    private readonly ILogger<IntentParser> _logger;
    private readonly List<(Regex Pattern, string Symbol)> _stockPatterns;
    private readonly List<(string Alias, string Symbol)> _fuzzyAliases;
    private readonly Lazy<PredictionEngine<IntentInput, IntentOutput>> _engine;
    private readonly Lock _predictLock = new();
    private readonly Dictionary<string, string> _answers;

    private static readonly (string Alias, string Symbol)[] MultiAssetAliases = BuildMultiAssetAliases();

    private static readonly (Regex Pattern, string CategoryKey)[] WealthCategoryRoutes =
    [
        (new Regex(@"\b(api ayarlari|api sayfa|api baglanti)\w*", RegexOptions.CultureInvariant), "ApiSources"),
        (new Regex(@"\b(borc|kredi|taksit)\w*", RegexOptions.CultureInvariant), "Liabilities"),
        (new Regex(@"\b(mevduat|kkm|vadeli|hesaplayici)\w*", RegexOptions.CultureInvariant), "DepositsBesTab"),
        (new Regex(@"\b(altin|gram altin|ceyrek|tam altin|altin s1)\w*", RegexOptions.CultureInvariant), "Gold"),
        (new Regex(@"\b(kripto|bitcoin|btc|ethereum|eth|coin)\w*", RegexOptions.CultureInvariant), "Crypto"),
        (new Regex(@"\b(doviz|dolar|usd|euro|eur|sterlin|gbp|kur)\w*", RegexOptions.CultureInvariant), "Forex"),
        (new Regex(@"\b(abd hisse|yabanci hisse|nasdaq|apple|tesla|nvidia|aapl|msft|nvda)\w*", RegexOptions.CultureInvariant), "EquityUs"),
        (new Regex(@"\b(tefas|yatirim fon|fonlar)\w*", RegexOptions.CultureInvariant), "FundTefas"),
        (new Regex(@"\b(etf|byf)\w*", RegexOptions.CultureInvariant), "Etf"),
        (new Regex(@"\b(tahvil|bono|sukuk|eurobond|dibs)\w*", RegexOptions.CultureInvariant), "BondSukuk"),
        (new Regex(@"\b(viop|turev|varant)\w*", RegexOptions.CultureInvariant), "DerivativeViop"),
        (new Regex(@"\b(emtia|gumus|platin|paladyum|petrol|brent)\w*", RegexOptions.CultureInvariant), "Commodity"),
        (new Regex(@"\b(bes|oks|bireysel emeklilik|devlet katkisi)\w*", RegexOptions.CultureInvariant), "BesOks"),
        (new Regex(@"\b(nakit|vadesiz)\w*", RegexOptions.CultureInvariant), "Cash"),
        (new Regex(@"\b(kitle fonlama|girisim|startup)\w*", RegexOptions.CultureInvariant), "Crowdfunding"),
        (new Regex(@"\b(bist pozisyon|bist hisse pozisyon|bist varlik)\w*", RegexOptions.CultureInvariant), "EquityTr"),
    ];

    public IntentParser(MLContext ml, IOptions<AppOptions> options, ILogger<IntentParser> logger)
    {
        _ml = ml;
        _logger = logger;
        _stockPatterns = BuildStockPatterns(options.Value.Stocks);
        // Yaklaşık eşleşme yalnızca tek kelimelik, en az 5 harfli adlarda (kısa adlarda yanlış eşleşme riski yüksek).
        _fuzzyAliases = options.Value.Stocks
            .SelectMany(s => new[] { s.Name }.Concat(s.Aliases).Select(alias => (Alias: Normalize(alias), s.Symbol)))
            .Where(a => a.Alias.Length >= 5 && !a.Alias.Contains(' '))
            .DistinctBy(a => a.Alias)
            .ToList();
        _engine = new Lazy<PredictionEngine<IntentInput, IntentOutput>>(Train);
        _answers = LoadIntents().Answers;
    }

    /// <summary>Hazır cevaplı niyetlerin cevabı (intents.json → "cevap"); cevabı kodda hesaplanan niyetlerde null.</summary>
    public string? Answer(string intent) => _answers.GetValueOrDefault(intent);

    public AssistantIntent Parse(string text)
    {
        var normalized = Normalize(text);
        var (masked, symbol, range) = ExtractEntities(normalized);
        var page = FindPage(normalized);

        // Alım-satım tavsiyesi istekleri modelin kararına bırakılmaz; her zaman yakalanır (SPK).
        if (AdviceRegex().IsMatch(normalized))
        {
            return new AssistantIntent(Intents.TavsiyeIste, 1f, symbol, range, page);
        }

        if (TryParseAppCommand(text, normalized, symbol, range, page) is { } appCommand)
        {
            return appCommand;
        }

        if (masked.Length == 0)
        {
            return new AssistantIntent(Intents.Bilinmiyor, 0f);
        }

        IntentOutput output;
        lock (_predictLock)
        {
            output = _engine.Value.Predict(new IntentInput { Text = masked });
        }

        var confidence = output.Score.Max();

        // "Yarın yağmur yağacak mı?" gibi sorular tahmin sorusu sanılmasın: hisse adı ya da tahmin kelimesi şart.
        // Yoksa asistan seçili hissenin tahminini söylerdi.
        if (output.PredictedLabel == Intents.TahminSor && symbol is null && !PredictionWordRegex().IsMatch(masked))
        {
            return new AssistantIntent(Intents.Bilinmiyor, confidence, Guess: Intents.TahminSor);
        }

        return confidence >= MinConfidence
            ? new AssistantIntent(output.PredictedLabel, confidence, symbol, range, page)
            : new AssistantIntent(Intents.Bilinmiyor, confidence, symbol, range, page, Guess: output.PredictedLabel);
    }

    /// <summary>
    /// Küçük harf (Türkçe kurallarıyla), Türkçe karakterler ASCII'ye ("ş" → "s"), kesme işareti silinir
    /// ("THYAO'yu" → "thyaoyu"), diğer noktalama boşluğa çevrilir. Türkçe klavyesi olmayan yazımlar da eşleşir.
    /// </summary>
    internal static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.ToLower(Turkish))
        {
            switch (c)
            {
                case '\'' or '’' or '‘' or '`' or '´':
                    break;
                case 'ç': builder.Append('c'); break;
                case 'ğ': builder.Append('g'); break;
                case 'ı' or 'î': builder.Append('i'); break;
                case 'ö': builder.Append('o'); break;
                case 'ş': builder.Append('s'); break;
                case 'ü' or 'û': builder.Append('u'); break;
                case 'â': builder.Append('a'); break;
                default: builder.Append(char.IsLetterOrDigit(c) ? FoldAccent(c) : ' '); break;
            }
        }

        return MultiSpaceRegex().Replace(builder.ToString(), " ").Trim();
    }

    /// <summary>Konuşma tanımanın bazen yazdığı Türkçe dışı harfleri sadeleştirir: "ý" → "y", "í" → "i", "é" → "e".</summary>
    private static char FoldAccent(char c)
    {
        if (c < 128)
        {
            return c;
        }

        foreach (var part in c.ToString().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(part) != UnicodeCategory.NonSpacingMark)
            {
                return part;
            }
        }

        return c;
    }

    /// <summary>"2 aylık" → "3A": istenen süreyi kapsayan en kısa grafik aralığı.</summary>
    internal static string ToRange(int months) => months switch
    {
        <= 1 => "1A",
        <= 3 => "3A",
        <= 6 => "6A",
        <= 12 => "1Y",
        _ => "2Y",
    };

    private (string Masked, string? Symbol, string? Range) ExtractEntities(string text)
    {
        // Hisse: metinde ilk geçen. Uzun adlar önce denenir ("bist 100", "bist"ten önce).
        string? symbol = null;
        var firstIndex = int.MaxValue;
        foreach (var (pattern, candidate) in _stockPatterns)
        {
            var match = pattern.Match(text);
            if (match.Success && match.Index < firstIndex)
            {
                symbol = candidate;
                firstIndex = match.Index;
            }
        }

        foreach (var (pattern, _) in _stockPatterns)
        {
            text = pattern.Replace(text, " hisse ");
        }

        // Tam eşleşme yoksa tek harf hatası tolere edilir ("akban" → Akbank, "asalsan" → Aselsan).
        // Konuşma tanıma özel adları bazen bir harf eksik ya da yanlış yazar.
        if (symbol is null && FindFuzzyStock(text) is { } fuzzy)
        {
            symbol = fuzzy.Symbol;
            text = text.Replace(fuzzy.Token, " hisse ");
        }

        // Aralık: "1 yıl", "son üç ay", "6 aylık", "yarım yıl" ya da doğrudan "3A", "1Y".
        string? range = null;
        var rangeMatch = RangeRegex().Match(text);
        if (rangeMatch.Success)
        {
            var amount = rangeMatch.Groups["n"].Value;
            var isYear = rangeMatch.Groups["u"].Value is "yil" or "sene";
            var months = amount == "yarim" ? 6
                : (int.TryParse(amount, out var number) ? number : NumberWords[amount]) * (isYear ? 12 : 1);
            range = ToRange(months);
            text = RangeRegex().Replace(text, " aralik ");
        }
        else if (ShortRangeRegex().Match(text) is { Success: true } shortMatch)
        {
            range = shortMatch.Value.ToUpperInvariant();
            text = ShortRangeRegex().Replace(text, " aralik ");
        }

        return (MultiSpaceRegex().Replace(text, " ").Trim(), symbol, range);
    }

    private (string Symbol, string Token)? FindFuzzyStock(string text)
    {
        foreach (var token in text.Split(' '))
        {
            foreach (var (alias, candidate) in _fuzzyAliases)
            {
                if (token.Length < alias.Length - 1)
                {
                    continue;
                }

                // Ek almış kelimelerde ("asalsanin") yalnızca adın uzunluğu kadar baş kısım karşılaştırılır.
                var head = token.Length > alias.Length ? token[..alias.Length] : token;
                if (EditDistance(head, alias) <= 1)
                {
                    return (candidate, token);
                }
            }
        }

        return null;
    }

    /// <summary>İki kelime arasındaki en az harf ekleme/silme/değiştirme sayısı (Levenshtein).</summary>
    internal static int EditDistance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    private static int? FindPage(string text) =>
        text.Contains("karsilastir") ? 1
        : text.Contains("veri kaynak") || text.Contains("kaynaklar") ? 2
        : text.Contains("profil") ? 3
        : text.Contains("portfoy") ? 4
        : text.Contains("varliklar") ? 5
        : text.Contains("hesaplama") || text.Contains("formul") || text.Contains("metodoloji") ? 6
        : text.Contains("genel bakis") || text.Contains("ana sayfa") || text.Contains("ana ekran") ? 0
        : null;

    private AssistantIntent? TryParseAppCommand(string rawText, string normalized, string? stockSymbol, string? range, int? page)
    {
        if (normalized.Length == 0)
        {
            return null;
        }

        // 1. Potansiyel / tüm yetenekler sorgusu
        if (CapabilityRegex().IsMatch(normalized))
        {
            return new AssistantIntent(Intents.Yardim, 1f);
        }

        // 2. İki adımlı onaylar
        if (normalized.Contains("sifirlamayi onayla") || (normalized.Contains("onayla") && normalized.Contains("sifirla")))
        {
            return new AssistantIntent(AssistantActions.PortfoySifirlaOnay, 1f);
        }

        if (normalized.Contains("cikisi onayla") || (normalized.Contains("onayla") && normalized.Contains("cikis")))
        {
            return new AssistantIntent(AssistantActions.CikisOnay, 1f);
        }

        // 3. Portföy sıfırlama isteği
        if (normalized.Contains("sifirla") && (normalized.Contains("portfoy") || normalized.Contains("bakiye") || normalized.Contains("varlik")))
        {
            return new AssistantIntent(AssistantActions.PortfoySifirla, 1f);
        }

        // 4. Oturum kapatma
        if (LogoutRegex().IsMatch(normalized))
        {
            return new AssistantIntent(AssistantActions.CikisIstek, 1f);
        }

        // 5. Devam eden güncellemeyi iptal etme
        if ((normalized.Contains("guncelle") || normalized.Contains("senkron")) && CancelWordRegex().IsMatch(normalized))
        {
            return new AssistantIntent(AssistantActions.VeriGuncelleIptal, 1f);
        }

        // 6. Canlı kur, altın, kripto, global fiyat güncelleme
        if (UpdateWordRegex().IsMatch(normalized)
            && (normalized.Contains("kur") || normalized.Contains("altin") || normalized.Contains("kripto") || normalized.Contains("emtia") || normalized.Contains("piyasa") || normalized.Contains("canli fiyat")))
        {
            return new AssistantIntent(AssistantActions.KurVeFiyatGuncelle, 1f);
        }

        // 7. Grafik duygu ekseni aç/kapat
        if (normalized.Contains("duygu eksen") && !normalized.Contains("nedir") && !normalized.Contains("ne demek"))
        {
            var enable = !OffWordRegex().IsMatch(normalized);
            return new AssistantIntent(AssistantActions.DuyguEkseniAyarla, 1f, Argument: enable ? "on" : "off");
        }

        // 8. Varlıklarım baz para birimi değiştirme
        if ((normalized.Contains("para birimi") || normalized.Contains("baz kur") || normalized.Contains("net deger"))
            && ChangeCurrencyVerbRegex().IsMatch(normalized))
        {
            var currency = ExtractTargetCurrency(normalized);
            if (currency is not null)
            {
                return new AssistantIntent(AssistantActions.ParaBirimiDegistir, 1f, Argument: currency);
            }
        }

        // 9. Vadeli Mevduat / KKM hesaplayıcı
        if ((normalized.Contains("mevduat") || normalized.Contains("kkm") || normalized.Contains("stopaj"))
            && (normalized.Contains("hesapla") || normalized.Contains("getiri") || normalized.Contains("ne kadar faiz") || normalized.Contains("faiz ver"))
            && !normalized.Contains("nedir"))
        {
            var calcArg = ParseTermDepositArguments(rawText);
            return new AssistantIntent(AssistantActions.MevduatHesapla, 1f, Argument: calcArg);
        }

        // 10. BES devlet katkısı hesaplayıcı
        if (Regex.IsMatch(normalized, @"\bbes\b", RegexOptions.CultureInvariant)
            && (normalized.Contains("hesapla") || normalized.Contains("devlet katk") || normalized.Contains("getiri"))
            && !normalized.Contains("nedir"))
        {
            var nums = ExtractNumbersPreservingDecimals(rawText);
            decimal? amount = nums.FirstOrDefault(n => n > 100m);
            amount ??= nums.Count > 0 ? nums[0] : null;
            return new AssistantIntent(AssistantActions.BesHesapla, 1f, Quantity: amount);
        }

        // 11. Yeni cüzdan oluşturma ("Emeklilik cüzdanı oluştur")
        if ((normalized.Contains("cuzdan") || (normalized.Contains("portfoy") && normalized.Contains("yeni")))
            && (normalized.Contains("olustur") || normalized.Contains("ekle") || normalized.Contains("ac")))
        {
            var walletName = ExtractWalletName(rawText);
            return new AssistantIntent(AssistantActions.CuzdanOlustur, 1f, Argument: walletName);
        }

        // 12. Taksit ödeme
        if (normalized.Contains("taksit") && (normalized.Contains("ode") || normalized.Contains("odeme")))
        {
            return new AssistantIntent(AssistantActions.TaksitOde, 1f);
        }

        // 13. Kredi / borç ekleme
        if ((normalized.Contains("kredi") || normalized.Contains("borc")) && normalized.Contains("ekle"))
        {
            var (amount, installments, title) = ParseLiabilityInput(rawText, normalized);
            return new AssistantIntent(AssistantActions.BorcEkle, 1f, Quantity: amount, Argument: $"{installments}|{title}");
        }

        // 14. Borçları listeleme
        if ((normalized.Contains("borc") || normalized.Contains("kredi"))
            && !OpenWordRegex().IsMatch(normalized)
            && (normalized.Contains("borcum") || normalized.Contains("borclar") || normalized.Contains("kredim") || normalized.Contains("krediler") || normalized.Contains("listele") || normalized.Contains("neler") || normalized.Contains("ne kadar")))
        {
            return new AssistantIntent(AssistantActions.BorcListele, 1f);
        }

        // 15. API anahtarları rehberi & bağlı anahtarlar (kelime sınırı şart: "yapıyor" içindeki "api" eşleşmesin)
        if (Regex.IsMatch(normalized, @"\bapi\b|\bapi\s*(?:key|anahtar|baglanti|ayar|sayfa|durum)", RegexOptions.CultureInvariant))
        {
            if (OpenWordRegex().IsMatch(normalized))
            {
                return new AssistantIntent(AssistantActions.VarlikKategoriAc, 1f, Page: 5, AssetCategory: "ApiSources");
            }

            return new AssistantIntent(AssistantActions.ApiBilgi, 1f);
        }

        // 16. Kayıtlı kartlar
        if ((normalized.Contains("kartlarim") || normalized.Contains("kayitli kart") || (normalized.Contains("kart") && (normalized.Contains("hangi") || normalized.Contains("listele") || normalized.Contains("goster") || normalized.Contains("var mi"))))
            && !normalized.Contains("ekle"))
        {
            return new AssistantIntent(AssistantActions.Kartlarim, 1f);
        }

        // 17. Son işlemler
        if (normalized.Contains("son islem") || normalized.Contains("islem gecmis") || normalized.Contains("islem defter") || normalized.Contains("islemlerim"))
        {
            return new AssistantIntent(AssistantActions.SonIslemler, 1f);
        }

        // 18. Portföy & Net Değer özeti (ama "portföyü aç" / "varlıklarımı aç" sayfa açma komutu kalsın)
        var isExplicitPageOpenOnly = page is 3 or 4 or 5 && OpenWordRegex().IsMatch(normalized)
            && !normalized.Contains("ozet") && !normalized.Contains("ne kadar") && !normalized.Contains("durum") && !normalized.Contains("neler");
        if (!isExplicitPageOpenOnly && PortfolioSummaryRegex().IsMatch(normalized))
        {
            return new AssistantIntent(AssistantActions.PortfoyOzet, 1f);
        }

        // 19. Profil bilgisi
        if ((normalized.Contains("profil bilgi") || normalized.Contains("hangi hesap") || normalized.Contains("oturum bilgi") || normalized.Contains("hesabim"))
            && !OpenWordRegex().IsMatch(normalized))
        {
            return new AssistantIntent(AssistantActions.ProfilBilgi, 1f);
        }

        // 20. Haber ve duygu özeti ("THYAO haberleri", "son haberler")
        if (normalized.Contains("haber")
            && !normalized.Contains("nereden")
            && !normalized.Contains("kaynak")
            && !normalized.Contains("guncelle")
            && !normalized.Contains("nasil")
            && !normalized.Contains("etkiliyor")
            && !normalized.Contains("dusurur")
            && !normalized.Contains("puanlan")
            && (stockSymbol is not null || normalized.Contains("son haber") || normalized.Contains("haberleri") || normalized.Contains("haber ozet")))
        {
            return new AssistantIntent(AssistantActions.HaberOzet, 1f, Symbol: stockSymbol);
        }

        // Çoklu varlık sembolü bul (BIST dışı)
        var (multiSymbol, multiMatchText) = FindMultiAssetSymbol(normalized);
        var resolvedSymbol = stockSymbol ?? multiSymbol;

        // 21. Emir verme: Alım / Satım (her hisse ve çoklu varlık için)
        var isBuyImperative = BuyVerbRegex().IsMatch(normalized) && !(range is not null && normalized.Contains("grafik"));
        var isSellImperative = SellVerbRegex().IsMatch(normalized);
        if ((isBuyImperative || isSellImperative) && (resolvedSymbol is not null || AllQuantityRegex().IsMatch(normalized)))
        {
            var (qty, explicitPrice, isAll) = ExtractOrderNumbers(rawText, normalized, multiMatchText);
            return new AssistantIntent(
                isBuyImperative ? AssistantActions.VarlikAl : AssistantActions.VarlikSat,
                1f,
                Symbol: resolvedSymbol,
                Quantity: qty,
                Price: explicitPrice,
                IsAllQuantity: isAll);
        }

        // 22. Varlıklarım alt kategorisi açma
        if ((OpenWordRegex().IsMatch(normalized) || normalized.Contains("kategori")) && FindWealthCategory(normalized) is { } catKey)
        {
            return new AssistantIntent(AssistantActions.VarlikKategoriAc, 1f, Page: 5, AssetCategory: catKey);
        }

        // 23. Sayfa açma (Profil=3, Portföy=4, Varlıklarım=5, Hesaplamalar=6)
        if (page is 3 or 4 or 5 or 6 && OpenWordRegex().IsMatch(normalized))
        {
            return new AssistantIntent(Intents.SayfaAc, 1f, Page: page);
        }

        // 24. Çoklu varlık fiyat / kur sorgusu
        if (stockSymbol is null
            && (multiSymbol is not null || normalized.Contains("kurlar") || normalized.Contains("doviz") || normalized.Contains("altin fiyat") || normalized.Contains("kripto fiyat"))
            && (PriceQueryWordRegex().IsMatch(normalized) || multiSymbol is not null && normalized.Split(' ').Length <= 3))
        {
            return new AssistantIntent(AssistantActions.VarlikFiyatSor, 1f, Symbol: multiSymbol);
        }

        return null;
    }

    private static (string? Symbol, string? MatchedAlias) FindMultiAssetSymbol(string normalized)
    {
        foreach (var (alias, sym) in MultiAssetAliases)
        {
            if (Regex.IsMatch(normalized, $@"\b{Regex.Escape(alias)}\w*", RegexOptions.CultureInvariant))
            {
                return (sym, alias);
            }
        }

        return (null, null);
    }

    private static string? FindWealthCategory(string normalized)
    {
        foreach (var (pattern, key) in WealthCategoryRoutes)
        {
            if (pattern.IsMatch(normalized))
            {
                return key;
            }
        }

        return null;
    }

    private static (decimal? Quantity, decimal? Price, bool IsAll) ExtractOrderNumbers(string rawText, string normalized, string? matchedAlias)
    {
        bool isAll = AllQuantityRegex().IsMatch(normalized);
        decimal? explicitPrice = null;
        var priceRegex = new Regex(@"(?<p>\d+(?:[.,]\d+)?)\s*(?:tl|lira|fiyat)(?:den|dan|ten|tan|la|le)?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var priceMatch = priceRegex.Match(rawText);
        string scrubbed = rawText;
        if (priceMatch.Success && TryParseFlexibleDecimal(priceMatch.Groups["p"].Value, out var parsedPrice) && parsedPrice > 0m)
        {
            explicitPrice = parsedPrice;
            scrubbed = priceRegex.Replace(scrubbed, " ");
        }

        // "ALTIN.S1" veya "BIST 100" içindeki rakamlar adet sanılmasın.
        if (!string.IsNullOrWhiteSpace(matchedAlias))
        {
            scrubbed = Regex.Replace(scrubbed, Regex.Escape(matchedAlias.Replace(" ", ".")), " ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            scrubbed = Regex.Replace(scrubbed, @"\bALTIN\.?S1\b|\bS1\b|\bXU100\b|\bXU030\b", " ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        var numbers = ExtractNumbersPreservingDecimals(scrubbed);
        decimal? qty = numbers.Count > 0 && numbers[0] > 0m ? numbers[0] : null;
        return (qty, explicitPrice, isAll);
    }

    private static string ParseTermDepositArguments(string rawText)
    {
        decimal principal = 100_000m;
        decimal rate = 45m;
        int days = 32;
        decimal stopaj = 10m;

        var rateMatch = Regex.Match(rawText, @"(?:%|yuzde\s*)(?<r>\d+(?:[.,]\d+)?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (rateMatch.Success && TryParseFlexibleDecimal(rateMatch.Groups["r"].Value, out var parsedRate))
        {
            rate = parsedRate;
        }

        var daysMatch = Regex.Match(rawText, @"(?<d>\d+)\s*(?:gun|gün)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (daysMatch.Success && int.TryParse(daysMatch.Groups["d"].Value, out var parsedDays) && parsedDays > 0)
        {
            days = parsedDays;
        }

        var stopajMatch = Regex.Match(rawText, @"stopaj\s*(?:%|yuzde\s*)?(?<s>\d+(?:[.,]\d+)?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (stopajMatch.Success && TryParseFlexibleDecimal(stopajMatch.Groups["s"].Value, out var parsedStopaj))
        {
            stopaj = parsedStopaj;
        }

        var nums = ExtractNumbersPreservingDecimals(rawText);
        var likelyPrincipal = nums.FirstOrDefault(n => n != rate && n != days && n != stopaj && n >= 100m);
        if (likelyPrincipal > 0m)
        {
            principal = likelyPrincipal;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{principal}|{rate}|{days}|{stopaj}");
    }

    private static (decimal Amount, int Installments, string Title) ParseLiabilityInput(string rawText, string normalized)
    {
        var nums = ExtractNumbersPreservingDecimals(rawText);
        var instMatch = Regex.Match(normalized, @"(?<n>\d+)\s*(?:taksit|ay)");
        int installments = instMatch.Success && int.TryParse(instMatch.Groups["n"].Value, out var i) && i > 0 ? i : 12;
        decimal amount = nums.FirstOrDefault(n => n != installments && n >= 100m);
        if (amount <= 0m)
        {
            amount = nums.FirstOrDefault(n => n != installments);
        }

        string title = normalized.Contains("konut") ? "Konut Kredisi"
            : normalized.Contains("arac") || normalized.Contains("tasit") ? "Taşıt Kredisi"
            : normalized.Contains("ihtiyac") ? "İhtiyaç Kredisi"
            : normalized.Contains("kart") ? "Kredi Kartı Borcu"
            : "Kredi / Borç";

        return (amount, installments, title);
    }

    private static string ExtractWalletName(string rawText)
    {
        var cleaned = Regex.Replace(rawText, @"\b(yeni|cuzdan|cüzdanı|cüzdan|portföyü|portfoy|olustur|oluştur|ekle|ac|aç|adında|adinda|adli|adlı|isminde)\b", " ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        cleaned = MultiSpaceRegex().Replace(cleaned, " ").Trim();
        return cleaned.Length >= 2 ? cleaned : "Özel Cüzdan";
    }

    private static string? ExtractTargetCurrency(string normalized)
    {
        if (normalized.Contains("usd") || normalized.Contains("dolar"))
        {
            return "USD";
        }

        if (normalized.Contains("eur") || normalized.Contains("euro") || normalized.Contains("avro"))
        {
            return "EUR";
        }

        if (normalized.Contains("try") || Regex.IsMatch(normalized, @"\btl\b", RegexOptions.CultureInvariant) || normalized.Contains("turk lirasi"))
        {
            return "TRY";
        }

        return null;
    }

    private static List<decimal> ExtractNumbersPreservingDecimals(string rawText)
    {
        var list = new List<decimal>();
        foreach (Match m in Regex.Matches(rawText, @"\d+(?:[.,]\d+)*", RegexOptions.CultureInvariant))
        {
            if (TryParseFlexibleDecimal(m.Value, out var val))
            {
                list.Add(val);
            }
        }

        return list;
    }

    private static bool TryParseFlexibleDecimal(string token, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        if (token.Contains(',') && token.Contains('.'))
        {
            return decimal.TryParse(token, NumberStyles.Number, Turkish, out value);
        }

        if (token.Contains(','))
        {
            return decimal.TryParse(token, NumberStyles.Number, Turkish, out value);
        }

        if (token.Contains('.'))
        {
            var lastDot = token.LastIndexOf('.');
            var decimalsPartLength = token.Length - lastDot - 1;
            if (decimalsPartLength == 3 && token.Count(c => c == '.') >= 1)
            {
                return decimal.TryParse(token.Replace(".", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out value);
            }

            return decimal.TryParse(token, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
        }

        return decimal.TryParse(token, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }

    private static (string Alias, string Symbol)[] BuildMultiAssetAliases() =>
        new (string Alias, string Symbol)[]
        {
            ("darphane altin sertifikasi", "ALTIN.S1"),
            ("altin sertifikasi", "ALTIN.S1"),
            ("altin s1", "ALTIN.S1"),
            ("altins1", "ALTIN.S1"),
            ("ceyrek altin", "XAU_CEYREK"),
            ("xau ceyrek", "XAU_CEYREK"),
            ("tam altin", "XAU_TAM"),
            ("xau tam", "XAU_TAM"),
            ("gram altin", "XAU_GR"),
            ("has altin", "XAU_GR"),
            ("xau gr", "XAU_GR"),
            ("altin", "XAU_GR"),
            ("gram gumus", "XAG_GR"),
            ("xag gr", "XAG_GR"),
            ("gumus", "XAG_GR"),
            ("platin", "XPT"),
            ("paladyum", "XPD"),
            ("ham petrol", "BRENT"),
            ("brent", "BRENT"),
            ("petrol", "BRENT"),
            ("amerikan dolari", "USD"),
            ("dolar", "USD"),
            ("usd", "USD"),
            ("euro", "EUR"),
            ("avro", "EUR"),
            ("eur", "EUR"),
            ("ingiliz sterlini", "GBP"),
            ("sterlin", "GBP"),
            ("pound", "GBP"),
            ("gbp", "GBP"),
            ("isvicre frangi", "CHF"),
            ("chf", "CHF"),
            ("bitcoin", "BTC"),
            ("btc", "BTC"),
            ("ethereum", "ETH"),
            ("ether", "ETH"),
            ("eth", "ETH"),
            ("solana", "SOL"),
            ("avalanche", "AVAX"),
            ("avax", "AVAX"),
            ("ripple", "XRP"),
            ("xrp", "XRP"),
            ("tether", "USDT"),
            ("usdt", "USDT"),
            ("usdc", "USDC"),
            ("apple", "AAPL"),
            ("aapl", "AAPL"),
            ("microsoft", "MSFT"),
            ("msft", "MSFT"),
            ("nvidia", "NVDA"),
            ("nvda", "NVDA"),
            ("amazon", "AMZN"),
            ("amzn", "AMZN"),
            ("alphabet", "GOOGL"),
            ("google", "GOOGL"),
            ("googl", "GOOGL"),
            ("tesla", "TSLA"),
            ("tsla", "TSLA"),
            ("sp500", "SPY"),
            ("spy", "SPY"),
            ("nasdaq", "QQQ"),
            ("qqq", "QQQ"),
            ("voo", "VOO"),
            ("aft", "AFT"),
            ("yay", "YAY"),
            ("mac", "MAC"),
            ("ppn", "PPN"),
            ("kur korumali mevduat", "KKM_TL"),
            ("kkm", "KKM_TL"),
            ("vadeli mevduat", "MEVDUAT_TL"),
            ("mevduat", "MEVDUAT_TL"),
            ("eurobond", "EUROBOND_USD"),
            ("dibs", "DIBS_TL"),
            ("sukuk", "SUKUK_TL"),
            ("viop", "VIOP_XU030"),
        }
        .OrderByDescending(x => x.Alias.Length)
        .ToArray();

    private static List<(Regex Pattern, string Symbol)> BuildStockPatterns(IEnumerable<StockOption> stocks) =>
        stocks
            .SelectMany(s => new[] { s.Symbol, s.Name }.Concat(s.Aliases).Select(alias => (Alias: Normalize(alias), s.Symbol)))
            .Where(a => a.Alias.Length >= 3)
            .DistinctBy(a => a.Alias)
            .OrderByDescending(a => a.Alias.Length)
            .Select(a => (new Regex($@"\b{Regex.Escape(a.Alias)}\w*", RegexOptions.CultureInvariant), a.Symbol))
            .ToList();

    private PredictionEngine<IntentInput, IntentOutput> Train()
    {
        var examples = LoadIntents().Examples
            .Select(e => new IntentInput { Text = ExtractEntities(Normalize(e.Text)).Masked, Intent = e.Intent })
            .ToList();

        var pipeline = _ml.Transforms.Conversion.MapValueToKey("Label", nameof(IntentInput.Intent))
            .Append(_ml.Transforms.Text.FeaturizeText("Features", nameof(IntentInput.Text)))
            .Append(_ml.MulticlassClassification.Trainers.SdcaMaximumEntropy(new SdcaMaximumEntropyMulticlassTrainer.Options
            {
                LabelColumnName = "Label",
                FeatureColumnName = "Features",
                NumberOfThreads = 1, // aynı örneklerle her seferinde aynı model
                MaximumNumberOfIterations = 300, L2Regularization = 0.00001f, // az düzenlileştirme: 30+ konuda olasılıklar yayvanlaşmasın
            }))
            .Append(_ml.Transforms.Conversion.MapKeyToValue("PredictedLabel"));

        var model = pipeline.Fit(_ml.Data.LoadFromEnumerable(examples));
        _logger.LogInformation("Asistanın niyet modeli {Count} örnekle eğitildi", examples.Count);
        return _ml.Model.CreatePredictionEngine<IntentInput, IntentOutput>(model);
    }

    /// <summary>
    /// intents.json'u okur. Her niyet ya yalnızca örnek cümle listesidir (cevabı kodda hesaplanan niyetler) ya da
    /// { "cevap": "...", "ornekler": [ ... ] } biçimindedir (hazır cevaplı niyetler).
    /// </summary>
    private static (List<(string Intent, string Text)> Examples, Dictionary<string, string> Answers) LoadIntents()
    {
        using var stream = typeof(IntentParser).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Gömülü kaynak bulunamadı: {ResourceName}");
        using var document = JsonDocument.Parse(stream);

        var examples = new List<(string, string)>();
        var answers = new Dictionary<string, string>();
        foreach (var intent in document.RootElement.EnumerateObject().Where(p => !p.Name.StartsWith('_')))
        {
            var list = intent.Value;
            if (intent.Value.ValueKind == JsonValueKind.Object)
            {
                answers[intent.Name] = intent.Value.GetProperty("cevap").GetString() ?? "";
                list = intent.Value.GetProperty("ornekler");
            }

            examples.AddRange(list.EnumerateArray().Select(e => (intent.Name, e.GetString() ?? "")));
        }

        return (examples, answers);
    }

    [GeneratedRegex(@"\b(tahmin|yuksel|dus|art|azal|yon|model|ertesi|yarin ne olur)\w*")]
    private static partial Regex PredictionWordRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"\b(?<n>\d{1,2}|on iki|yirmi dort|bir|iki|uc|dort|bes|alti|yedi|sekiz|dokuz|on|yarim|bu|gecen|son)\s*(?<u>ay|yil|sene)\w*")]
    private static partial Regex RangeRegex();

    [GeneratedRegex(@"\b([136]a|[12]y)\b")]
    private static partial Regex ShortRangeRegex();

    [GeneratedRegex(@"\b(alayim|alalim|alsam|satayim|satalim|satsam|almali|satmali|alinir|satilir|tavsiye|oner|yatirim yap|kazandirir|kazandiracak)\w*")]
    private static partial Regex AdviceRegex();

    [GeneratedRegex(@"\b(potansiyel|yetenek|tum yetenek|tum komut|neler yapabil|hangi islem|kapsam)\w*")]
    private static partial Regex CapabilityRegex();

    [GeneratedRegex(@"\b(cikis yap|oturumu kapat|cikmak istiyorum)\w*")]
    private static partial Regex LogoutRegex();

    [GeneratedRegex(@"\b(iptal|durdur|vazgec)\w*")]
    private static partial Regex CancelWordRegex();

    [GeneratedRegex(@"\b(guncelle|yenile|senkronize|cek)\w*")]
    private static partial Regex UpdateWordRegex();

    [GeneratedRegex(@"\b(kapat|gizle|kaldir)\w*")]
    private static partial Regex OffWordRegex();

    [GeneratedRegex(@"\b(yap|cevir|degistir|goster|ayarla)\w*")]
    private static partial Regex ChangeCurrencyVerbRegex();

    [GeneratedRegex(@"\b(ac|git|goster|sayfa|ekran|gec)\w*")]
    private static partial Regex OpenWordRegex();

    [GeneratedRegex(@"\b(portfoy ozet|portfoyum|net degerim|pozisyonlarim|acik pozisyon|ne kadar param|kar zararim|kardayim|varliklarim neler|elimde ne var|portfoy durumu|nakitim ne kadar)\w*")]
    private static partial Regex PortfolioSummaryRegex();

    [GeneratedRegex(@"\b(satin al|al|yatir)\b")]
    private static partial Regex BuyVerbRegex();

    [GeneratedRegex(@"\b(sat|bozdur)\b")]
    private static partial Regex SellVerbRegex();

    [GeneratedRegex(@"\b(tum|tumu|tumunu|hepsi|hepsini)\b")]
    private static partial Regex AllQuantityRegex();

    [GeneratedRegex(@"\b(kac|fiyat|ne kadar|kur|kurlari|kurlar|durum|ne oldu|degeri)\w*")]
    private static partial Regex PriceQueryWordRegex();

    /// <summary>Model girdisi (ML.NET için public olmalı).</summary>
    public sealed class IntentInput
    {
        public string Text { get; set; } = "";

        public string Intent { get; set; } = "";
    }

    /// <summary>Model çıktısı: tahmin edilen niyet ve her niyetin olasılığı.</summary>
    public sealed class IntentOutput
    {
        public string PredictedLabel { get; set; } = "";

        public float[] Score { get; set; } = [];
    }
}
