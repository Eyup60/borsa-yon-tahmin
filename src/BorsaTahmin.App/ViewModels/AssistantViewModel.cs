using System.Collections.ObjectModel;
using System.Globalization;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Exceptions;
using BorsaTahmin.Core.Models;
using BorsaTahmin.ML.Assistant;
using BorsaTahmin.ML.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.App.ViewModels;

/// <summary>Sohbetteki bir mesaj.</summary>
public sealed record ChatMessage(string Text, bool FromUser);

/// <summary>
/// Yardım asistanı: mesajı <see cref="IntentParser"/> ile anlar. Komutları mevcut panellere uygular (hisse seç, aralık
/// değiştir, sayfa aç), fiyat sorularını yerel veritabanından hesaplar, kavram sorularına intents.json'daki hazır
/// cevapla karşılık verir. Büyük dil modeli, hesap veya internet kullanmaz. Yatırım tavsiyesi vermez.
/// Mesaj metinleri günlüğe yazılmaz.
/// </summary>
public sealed partial class AssistantViewModel(
    IntentParser parser,
    StockListViewModel stocks,
    ChartViewModel chart,
    IDirectionPredictor predictor,
    IMarketDataRepository repository,
    ModelStore models,
    ILogger<AssistantViewModel> logger) : ObservableObject
{
    private const string Disclaimer = "Bu bir yatırım tavsiyesi değildir.";

    /// <summary>Model eşiğin altında ama bundan eminse, tahmin ettiği bilgi konusunun cevabı çekinceyle verilir.</summary>
    private const float GuessConfidence = 0.2f;

    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    public ObservableCollection<ChatMessage> Messages { get; } =
    [
        new("Merhaba! Hisse gösterebilir, fiyat ve değişimleri hesaplayabilir, borsa kavramlarını ve uygulamayı anlatabilirim. " +
            "Ne sormak istersiniz?", false),
    ];

    /// <summary>Mesaj kutusunun altındaki hazır sorular.</summary>
    public IReadOnlyList<string> Suggestions { get; } =
        ["Neler yapabilirsin?", "ASELS'i göster", "Bugün en çok yükselen?", "RSI nedir?"];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private string _input = "";

    /// <summary>Asistan paneli açık mı?</summary>
    [ObservableProperty]
    private bool _isOpen;

    /// <summary>Cevap hazırlanırken true ("Yazıyor…").</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>Asistan bir sayfayı açmak istediğinde yayınlanır; ana pencere dinler (0, 1, 2).</summary>
    public event Action<int>? PageRequested;

    [RelayCommand]
    private void Toggle() => IsOpen = !IsOpen;

    [RelayCommand(CanExecute = nameof(CanSend))]
    private Task SendAsync()
    {
        var text = Input;
        Input = "";
        return AskAsync(text);
    }

    private bool CanSend() => !string.IsNullOrWhiteSpace(Input);

    [RelayCommand]
    private Task UseSuggestionAsync(string text) => AskAsync(text);

    /// <summary>Bir mesajı işler ve cevabı ekler.</summary>
    public async Task AskAsync(string text, CancellationToken ct = default)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            return;
        }

        Messages.Add(new ChatMessage(text, true));
        IsBusy = true;
        try
        {
            // İlk mesajda model eğitilir; arayüz donmasın diye arka planda çalışır.
            var intent = await Task.Run(() => parser.Parse(text), ct);
            Messages.Add(new ChatMessage(await RespondAsync(intent, ct), false));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Asistan cevap veremedi");
            Messages.Add(new ChatMessage("Bir sorun oluştu, cevap veremedim. Ayrıntılar günlükte.", false));
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<string> RespondAsync(AssistantIntent intent, CancellationToken ct) => intent.Name switch
    {
        // Komutlar
        Intents.HisseGoster => ShowStock(intent),
        Intents.AralikDegistir => ChangeRange(intent),
        Intents.SayfaAc => OpenPage(intent.Page),
        Intents.VeriGuncelle => OpenPage(2, "Veriler Veri Kaynakları sayfasından güncellenir; sayfayı açtım."),

        // Veriden hesaplanan cevaplar
        Intents.FiyatSor => DescribePrice(intent),
        Intents.TahminSor => await DescribePredictionAsync(intent, ct),
        Intents.DonemDegisim => await DescribePeriodChangeAsync(intent, ct),
        Intents.EnYuksekDusuk => await DescribeHighLowAsync(intent, ct),
        Intents.EnCokYukselen => DescribeMovers(rising: true),
        Intents.EnCokDusen => DescribeMovers(rising: false),
        Intents.HacimSor => await DescribeVolumeAsync(intent, ct),
        Intents.BasariOrani => DescribeModelScores(),
        Intents.HisseNedir when Find(intent.Symbol) is { } stock => DescribeStock(stock),

        // Emin değil ama bir bilgi konusuna benziyor: komut çalıştırmadan, çekinceyle cevap ver.
        Intents.Bilinmiyor when intent is { Guess: Intents.KonuDisi, Confidence: >= GuessConfidence } =>
            parser.Answer(Intents.KonuDisi)!,
        Intents.Bilinmiyor when intent is { Guess: { } guess, Confidence: >= GuessConfidence } && parser.Answer(guess) is { } likely =>
            "Tam emin olamadım ama şunu soruyorsanız: " + likely,

        // Hazır cevaplar (intents.json → "cevap")
        _ => parser.Answer(intent.Name)
            ?? "Tam anlayamadım. Örneğin \"ASELS'i göster\", \"GARAN son 3 ayda ne kadar değişti?\" ya da \"RSI nedir?\" " +
               "yazabilirsiniz; tüm konular için \"neler yapabilirsin\" yazın.",
    };

    private string ShowStock(AssistantIntent intent)
    {
        if (NotTracked(intent) is { } notTracked)
        {
            return notTracked;
        }

        if (Find(intent.Symbol) is not { } stock)
        {
            return $"Hangi hisseyi göstereyim? Takip edilenler: {TrackedSymbols()}.";
        }

        Select(stock);
        if (intent.Range is { } range)
        {
            chart.SelectedRange = range;
            return $"{stock.Symbol} ({stock.Name}) grafiği açıldı, {ChartViewModel.RangeLabel(range)}.";
        }

        return $"{stock.Symbol} ({stock.Name}) grafiği açıldı.";
    }

    private string ChangeRange(AssistantIntent intent)
    {
        if (intent.Range is not { } range)
        {
            return "Hangi aralık? 1 ay, 3 ay, 6 ay, 1 yıl veya 2 yıl yazabilirsiniz.";
        }

        if (Find(intent.Symbol) is { } stock)
        {
            Select(stock);
        }

        chart.SelectedRange = range;
        PageRequested?.Invoke(0);
        var symbol = stocks.SelectedStock?.Symbol;
        return symbol is null
            ? $"Grafik {ChartViewModel.RangeLabel(range)} olarak ayarlandı."
            : $"{symbol} grafiği {ChartViewModel.RangeLabel(range)} gösteriyor.";
    }

    private string DescribePrice(AssistantIntent intent)
    {
        if (Resolve(intent, "Hangi hissenin fiyatını sordunuz?", out var stock) is { } problem)
        {
            return problem;
        }

        if (stock.LastClose is null)
        {
            return NoData(stock);
        }

        var change = stock.ChangePercent is null ? "" : $" ({stock.ChangeText}, önceki güne göre)";
        return $"{stock.Symbol} son kapanış: {stock.LastCloseText} {Unit(stock)}{change}.";
    }

    private async Task<string> DescribePredictionAsync(AssistantIntent intent, CancellationToken ct)
    {
        if (Resolve(intent, "Hangi hisse için tahmin istiyorsunuz?", out var stock) is { } problem)
        {
            return problem;
        }

        try
        {
            // Tahmin, son fiyat gününün kapanışından sonraki işlem günü içindir (tahmin kartıyla aynı).
            var referenceDay = stock.LastDate ?? DateOnly.FromDateTime(DateTime.Today);
            var result = await predictor.PredictNextDayAsync(stock.Symbol, referenceDay, ct: ct);
            var direction = result.Direction == Direction.Yukselis ? "▲ Yükseliş" : "▼ Düşüş";
            return string.Format(
                Turkish,
                "Model {0}: {1} için {2:dd.MM.yyyy} tahmini {3}, olasılık %{4:0}. {5}",
                result.ModelName, stock.Symbol, result.ForDate.ToDateTime(TimeOnly.MinValue), direction, result.Probability * 100, Disclaimer);
        }
        catch (ModelNotFoundException)
        {
            return "Yön modeli bulunamadı — Trainer'ı çalıştırmak gerekiyor.";
        }
        catch (InvalidOperationException)
        {
            // Yön modeli en az 40 işlem günlük fiyat geçmişi ister.
            return $"{stock.Symbol} için tahmin yapacak kadar fiyat verisi yok (en az 40 işlem günü gerekir). Önce verileri güncellemek gerekiyor.";
        }
    }

    /// <summary>"GARAN son 3 ayda ne kadar değişti?" — dönem başı ve sonu kapanışı, dönemin en yüksek ve en düşüğü.</summary>
    private async Task<string> DescribePeriodChangeAsync(AssistantIntent intent, CancellationToken ct)
    {
        if (Resolve(intent, "Hangi hissenin değişimini soruyorsunuz?", out var stock) is { } problem)
        {
            return problem;
        }

        var range = intent.Range ?? "1A";
        var bars = await repository.GetPricesAsync(stock.Symbol, ChartViewModel.RangeStart(range, DateTime.Today), ct);
        if (bars.Count < 2)
        {
            return NoData(stock);
        }

        var first = bars[0];
        var last = bars[^1];
        var change = first.Close == 0 ? 0 : (double)((last.Close - first.Close) / first.Close * 100);
        var high = bars.MaxBy(b => b.High)!;
        var low = bars.MinBy(b => b.Low)!;
        return string.Format(
            Turkish,
            "{0} {1} %{2:0.0} {3} ({4:N2} → {5:N2} {6}). Bu dönemde en yüksek {7:N2} ({8:dd.MM}), en düşük {9:N2} {6} ({10:dd.MM}).",
            stock.Symbol, RangeLocative(range), Math.Abs(change), change >= 0 ? "yükseldi" : "düştü",
            first.Close, last.Close, Unit(stock), high.High, Day(high), low.Low, Day(low));
    }

    /// <summary>"ASELS'in 1 yıllık en yükseği" — varsayılan dönem 1 yıl (52 hafta).</summary>
    private async Task<string> DescribeHighLowAsync(AssistantIntent intent, CancellationToken ct)
    {
        if (Resolve(intent, "Hangi hissenin en yüksek ve en düşük fiyatını soruyorsunuz?", out var stock) is { } problem)
        {
            return problem;
        }

        var range = intent.Range ?? "1Y";
        var bars = await repository.GetPricesAsync(stock.Symbol, ChartViewModel.RangeStart(range, DateTime.Today), ct);
        if (bars.Count == 0)
        {
            return NoData(stock);
        }

        var high = bars.MaxBy(b => b.High)!;
        var low = bars.MinBy(b => b.Low)!;
        return string.Format(
            Turkish,
            "{0} {1} en yüksek {2:N2} {3} ({4:dd.MM.yyyy}), en düşük {5:N2} {3} ({6:dd.MM.yyyy}). Son kapanış {7:N2} {3}.",
            stock.Symbol, RangeLocative(range), high.High, Unit(stock), Day(high), low.Low, Day(low), bars[^1].Close);
    }

    /// <summary>Son işlem gününde en çok yükselen ya da düşen hisseler (endeks hariç).</summary>
    private string DescribeMovers(bool rising)
    {
        var movers = stocks.Stocks
            .Where(s => !s.IsIndex && s.ChangePercent is { } c && (rising ? c > 0 : c < 0))
            .OrderBy(s => rising ? -s.ChangePercent!.Value : s.ChangePercent!.Value)
            .Take(3)
            .Select(s => $"{s.Symbol} {s.ChangeText}")
            .ToList();

        if (stocks.Stocks.All(s => s.ChangePercent is null))
        {
            return "Henüz fiyat verisi yok. Önce verileri güncellemek gerekiyor.";
        }

        return movers.Count == 0
            ? $"Son işlem gününde {(rising ? "yükselen" : "düşen")} hisse yok."
            : $"Son işlem gününde en çok {(rising ? "yükselenler" : "düşenler")}: {string.Join(", ", movers)}.";
    }

    /// <summary>Son işlem gününün hacmi ve önceki 20 günün ortalamasına göre farkı.</summary>
    private async Task<string> DescribeVolumeAsync(AssistantIntent intent, CancellationToken ct)
    {
        if (Resolve(intent, "Hangi hissenin hacmini soruyorsunuz?", out var stock) is { } problem)
        {
            return problem;
        }

        var bars = await repository.GetPricesAsync(stock.Symbol, DateOnly.FromDateTime(DateTime.Today.AddDays(-45)), ct);
        if (bars.Count == 0)
        {
            return NoData(stock);
        }

        var last = bars[^1];
        var previous = bars.SkipLast(1).TakeLast(20).ToList();
        var text = string.Format(Turkish, "{0} son işlem gününde ({1:dd.MM}) {2:N0} adet işlem gördü", stock.Symbol, Day(last), last.Volume);
        if (previous.Count == 0 || previous.Average(b => b.Volume) is var average && average == 0)
        {
            return text + ".";
        }

        var difference = (last.Volume - average) / average * 100;
        return text + string.Format(
            Turkish, "; bu, önceki {0} günün ortalamasının %{1:0} {2}.", previous.Count, Math.Abs(difference), difference >= 0 ? "üzerinde" : "altında");
    }

    /// <summary>Eğitimde kaydedilen doğruluk, F1 ve AUC (direction_metrics.json). Model yoksa ölçütleri açıklar.</summary>
    private string DescribeModelScores()
    {
        var metrics = models.ReadMetrics(ModelStore.DirectionMetrics);
        if (metrics.Count == 0)
        {
            return "Yön modelleri henüz eğitilmedi, bu yüzden başarı ölçütleri yok. Eğitildiğinde Model Karşılaştırma sayfasında " +
                   "doğruluk (doğru tahmin oranı), F1 ve AUC gösterilecek. F1 ve AUC, yükseliş ve düşüş günleri eşit sayıda " +
                   "olmadığında doğruluktan daha güvenilir ölçütlerdir; %50 civarı bir sonuç yazı tura ile aynı demektir.";
        }

        var lines = metrics.Select(m => string.Format(
            Turkish, "Model {0}: doğruluk %{1:0.0}, F1 {2:0.00}, AUC {3:0.00}", m.ModelName, m.Accuracy * 100, m.F1, m.Auc));
        return $"Son eğitim ({metrics[0].TrainedAt.ToString("dd.MM.yyyy", Turkish)}) test dönemi sonuçları: " +
               string.Join("; ", lines) + ". Geçmiş başarı gelecekteki sonuçların garantisi değildir.";
    }

    /// <summary>"THYAO nedir?" — hisse kodunun açıklaması; endeks için endeksi anlatır.</summary>
    private static string DescribeStock(StockItemViewModel stock) => stock.IsIndex
        ? $"{stock.Symbol} ({stock.Name}), Borsa İstanbul'da işlem gören en büyük 100 şirketin hisselerinden hesaplanan endekstir; " +
          "piyasanın genel yönünü gösterir. Değeri TL değil puan olarak ifade edilir."
        : $"{stock.Symbol}, {stock.Name} şirketinin Borsa İstanbul'daki hisse kodudur. Grafiğini görmek için \"{stock.Symbol}'i göster\" yazabilirsiniz.";

    private string OpenPage(int? page, string? message = null)
    {
        if (page is not { } index)
        {
            return "Hangi sayfa? Genel Bakış, Model Karşılaştırma veya Veri Kaynakları.";
        }

        PageRequested?.Invoke(index);
        return message ?? $"{MainWindowViewModel.PageTitles[index]} sayfası açıldı.";
    }

    /// <summary>
    /// Mesajdaki hisseyi, yoksa seçili hisseyi bulur. Listede olmayan bir hisse geçiyorsa ya da hiç hisse yoksa
    /// kullanıcıya söylenecek metni döndürür (başka bir hisseyle cevap vermemek için).
    /// </summary>
    private string? Resolve(AssistantIntent intent, string question, out StockItemViewModel stock)
    {
        stock = null!;
        if (NotTracked(intent) is { } notTracked)
        {
            return notTracked;
        }

        if ((Find(intent.Symbol) ?? stocks.SelectedStock) is not { } found)
        {
            return question;
        }

        stock = found;
        return null;
    }

    private string? NotTracked(AssistantIntent intent) =>
        intent.Symbol is { } symbol && Find(symbol) is null
            ? $"{symbol} takip edilen hisseler arasında değil. Takip edilenler: {TrackedSymbols()}."
            : null;

    private string TrackedSymbols() => string.Join(", ", stocks.Stocks.Select(s => s.Symbol));

    private StockItemViewModel? Find(string? symbol) =>
        symbol is null ? null : stocks.Stocks.FirstOrDefault(s => s.Symbol == symbol);

    private void Select(StockItemViewModel stock)
    {
        stocks.SelectedStock = stock;
        PageRequested?.Invoke(0);
    }

    private static string NoData(StockItemViewModel stock) =>
        $"{stock.Symbol} için kayıtlı fiyat yok. Önce verileri güncellemek gerekiyor.";

    private static string Unit(StockItemViewModel stock) => stock.IsIndex ? "puan" : "TL";

    private static DateTime Day(PriceBar bar) => bar.Date.ToDateTime(TimeOnly.MinValue);

    /// <summary>"3A" → "son 3 ayda", "1Y" → "son 1 yılda".</summary>
    internal static string RangeLocative(string range) => range switch
    {
        "1A" => "son 1 ayda",
        "3A" => "son 3 ayda",
        "6A" => "son 6 ayda",
        "1Y" => "son 1 yılda",
        "2Y" => "son 2 yılda",
        _ => "bu dönemde",
    };
}
