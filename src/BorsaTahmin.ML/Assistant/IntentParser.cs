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
        : text.Contains("genel bakis") || text.Contains("ana sayfa") || text.Contains("ana ekran") ? 0
        : null;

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
