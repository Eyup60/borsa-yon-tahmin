using System.Collections.ObjectModel;
using System.Globalization;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Exceptions;
using BorsaTahmin.Core.Models;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Core.Wealth;
using BorsaTahmin.ML.Assistant;
using BorsaTahmin.ML.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.App.ViewModels;

/// <summary>Sohbetteki bir mesaj.</summary>
public sealed record ChatMessage(string Text, bool FromUser);

/// <summary>
/// Yardım asistanı: mesajı <see cref="IntentParser"/> ile anlar. Grafik, portföy alım–satımı, çoklu varlık,
/// mevduat/BES hesaplayıcı, borç takibi, haber/duygu ve yön tahminleri dahil tüm uygulamayı yönetir.
/// İnternet/LLM gerektirmez; yatırım tavsiyesi vermez; mesajlar diske kaydedilmez.
/// </summary>
public sealed partial class AssistantViewModel(
    IntentParser parser,
    StockListViewModel stocks,
    ChartViewModel chart,
    IDirectionPredictor predictor,
    IMarketDataRepository repository,
    ModelStore models,
    ILogger<AssistantViewModel> logger,
    PortfolioViewModel? portfolio = null,
    WealthViewModel? wealth = null,
    DataSourcesViewModel? dataSources = null,
    AuthViewModel? auth = null,
    IWealthRepository? wealthRepo = null,
    IOptions<AppOptions>? appOptions = null) : ObservableObject
{
    private const string Disclaimer = "Bu bir yatırım tavsiyesi değildir.";

    /// <summary>Model eşiğin altında ama bundan eminse, tahmin ettiği bilgi konusunun cevabı çekinceyle verilir.</summary>
    private const float GuessConfidence = 0.2f;

    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private bool _pendingResetConfirmation;
    private bool _pendingLogoutConfirmation;

    public ObservableCollection<ChatMessage> Messages { get; } =
    [
        new("Merhaba! Uygulamadaki tüm modülleri benimle yönetebilirsiniz: hisse/altın/döviz/kripto alım-satımı, " +
            "portföy ve net değer özeti, canlı fiyatlar, mevduat/BES hesaplama, grafik & AI tahminleri. Tüm komutlar için \"potansiyelin ne?\" yazın.", false),
    ];

    /// <summary>Mesaj kutusunun altındaki hazır sorular.</summary>
    public IReadOnlyList<string> Suggestions { get; } =
        ["Potansiyelin ne?", "Portföy özetim", "Altın ve kurlar", "Bugün en çok yükselen?", "Verileri güncelle", "Mevduat hesapla"];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private string _input = "";

    /// <summary>Asistan paneli açık mı?</summary>
    [ObservableProperty]
    private bool _isOpen;

    /// <summary>Cevap hazırlanırken true ("Yazıyor…").</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>Asistan bir sayfayı açmak istediğinde yayınlanır; ana pencere dinler (0..5).</summary>
    public event Action<int>? PageRequested;

    /// <summary>Asistan Varlıklarım alt kategorisini veya sekmesini açmak istediğinde yayınlanır.</summary>
    public event Action<string>? WealthSectionRequested;

    [RelayCommand]
    private void Toggle() => IsOpen = !IsOpen;

    [RelayCommand]
    private void ClearChat()
    {
        _pendingResetConfirmation = false;
        _pendingLogoutConfirmation = false;
        Messages.Clear();
        Messages.Add(new("Sohbet temizlendi. Nasıl yardımcı olabilirim? Tüm komutlar için \"potansiyelin ne?\" yazabilirsiniz.", false));
    }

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

    private async Task<string> RespondAsync(AssistantIntent intent, CancellationToken ct)
    {
        if (!(appOptions?.Value.Features.Wealth ?? true) && IsWealthFeatureAction(intent))
        {
            return "Çoklu varlık modülü şu anda yapılandırma üzerinden kapalı (Features:Wealth = false). BIST hisseleri ve temel portföy işlemleri aktiftir.";
        }

        if (auth?.IsGuest == true && IsGuestRestrictedAction(intent.Name))
        {
            return "Bu işlem için hesap girişi gerekir. Sol alt köşeden \"Giriş Yap\" diyerek hesap oluşturabilir veya oturum açabilirsiniz.";
        }

        return intent.Name switch
    {
        // Gezinme & Veri senkronizasyonu
        Intents.HisseGoster => ShowStock(intent),
        Intents.AralikDegistir => ChangeRange(intent),
        Intents.SayfaAc => OpenPage(intent.Page),
        Intents.VeriGuncelle => TriggerDataSync(),
        AssistantActions.VeriGuncelleIptal => CancelDataSync(),
        AssistantActions.KurVeFiyatGuncelle => await SyncWealthQuotesAsync(ct),
        AssistantActions.VarlikKategoriAc => OpenWealthCategory(intent.AssetCategory),

        // Tüm uygulama işlemleri (Portföy, Çoklu Varlık, Hesaplayıcı, Borç, API, Profil)
        AssistantActions.VarlikAl => await BuyAssetAsync(intent, ct),
        AssistantActions.VarlikSat => await SellAssetAsync(intent, ct),
        AssistantActions.PortfoyOzet => await SummarizePortfolioAsync(ct),
        AssistantActions.SonIslemler => await ListRecentTransactionsAsync(ct),
        AssistantActions.Kartlarim => ListSavedCards(),
        AssistantActions.PortfoySifirla => RequestPortfolioReset(),
        AssistantActions.PortfoySifirlaOnay => await ConfirmPortfolioResetAsync(ct),
        AssistantActions.VarlikFiyatSor => await DescribeWealthPriceAsync(intent.Symbol, ct),
        AssistantActions.ParaBirimiDegistir => await ChangeWealthCurrencyAsync(intent.Argument, ct),
        AssistantActions.MevduatHesapla => CalculateTermDeposit(intent.Argument),
        AssistantActions.BesHesapla => CalculateBes(intent.Quantity),
        AssistantActions.BorcListele => await ListLiabilitiesAsync(ct),
        AssistantActions.BorcEkle => await AddLiabilityAsync(intent, ct),
        AssistantActions.TaksitOde => await PayInstallmentAsync(ct),
        AssistantActions.CuzdanOlustur => await CreateWalletAsync(intent.Argument, ct),
        AssistantActions.HaberOzet => await SummarizeNewsAsync(intent, ct),
        AssistantActions.DuyguEkseniAyarla => SetSentimentAxis(intent.Argument),
        AssistantActions.ApiBilgi => await DescribeApiKeysAsync(ct),
        AssistantActions.ProfilBilgi => DescribeProfile(),
        AssistantActions.CikisIstek => RequestLogout(),
        AssistantActions.CikisOnay => ConfirmLogout(),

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
            ?? "Tam anlayamadım. Örneğin \"ASELS'i göster\", \"5 gr altın al\", \"portföy özetim\" veya \"mevduat hesapla\" " +
               "yazabilirsiniz; tüm komutlar için \"potansiyelin ne?\" yazın.",
        };
    }

    private static bool IsWealthFeatureAction(AssistantIntent intent) =>
        (intent.Name == Intents.SayfaAc && intent.Page == 5)
        || intent.Name is
            AssistantActions.KurVeFiyatGuncelle or
            AssistantActions.VarlikKategoriAc or
            AssistantActions.VarlikFiyatSor or
            AssistantActions.ParaBirimiDegistir or
            AssistantActions.BorcListele or
            AssistantActions.BorcEkle or
            AssistantActions.TaksitOde or
            AssistantActions.CuzdanOlustur or
            AssistantActions.ApiBilgi;

    private static bool IsGuestRestrictedAction(string actionName) => actionName is
        AssistantActions.VarlikAl or
        AssistantActions.VarlikSat or
        AssistantActions.PortfoyOzet or
        AssistantActions.SonIslemler or
        AssistantActions.Kartlarim or
        AssistantActions.PortfoySifirla or
        AssistantActions.PortfoySifirlaOnay or
        AssistantActions.ParaBirimiDegistir or
        AssistantActions.BorcListele or
        AssistantActions.BorcEkle or
        AssistantActions.TaksitOde or
        AssistantActions.CuzdanOlustur or
        AssistantActions.ApiBilgi or
        AssistantActions.ProfilBilgi or
        AssistantActions.VarlikKategoriAc;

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
            return "Hangi sayfa? Genel Bakış, Model Karşılaştırma, Veri Kaynakları, Profil, Portföy, Varlıklarım veya Hesaplamalar & Formüller.";
        }

        PageRequested?.Invoke(index);
        return message ?? $"{MainWindowViewModel.PageTitles[index]} sayfası açıldı.";
    }

    private string TriggerDataSync()
    {
        if (dataSources is null)
        {
            return OpenPage(2, "Veriler Veri Kaynakları sayfasından güncellenir; sayfayı açtım.");
        }

        PageRequested?.Invoke(2);
        if (dataSources.IsSyncing)
        {
            return $"Veri güncellemesi zaten devam ediyor ({dataSources.ProgressPercentText} — {dataSources.ProgressStep}).";
        }

        _ = dataSources.SyncAllCommand.ExecuteAsync(null);
        return "Veri Kaynakları sayfasını açtım ve BIST fiyat, haber, KAP ile GDELT güncellemesini başlattım.";
    }

    private string CancelDataSync()
    {
        if (dataSources is null || !dataSources.IsSyncing)
        {
            return "Şu anda devam eden bir veri güncellemesi yok.";
        }

        dataSources.CancelSyncCommand.Execute(null);
        return "Devam eden veri güncellemesi iptal edildi.";
    }

    private async Task<string> SyncWealthQuotesAsync(CancellationToken ct)
    {
        if (wealth is null)
        {
            return "Çoklu varlık modülü şu anda bağlı değil.";
        }

        PageRequested?.Invoke(5);
        await wealth.EnsureLoadedAsync(ct);
        await wealth.SyncLiveQuotesCommand.ExecuteAsync(null);
        return string.IsNullOrWhiteSpace(wealth.FeedbackMessage)
            ? $"Canlı kurlar ve varlık fiyatları güncellendi. {wealth.FxStatusSummary}"
            : wealth.FeedbackMessage;
    }

    private string OpenWealthCategory(string? categoryKey)
    {
        var key = string.IsNullOrWhiteSpace(categoryKey) ? "All" : categoryKey;
        WealthSectionRequested?.Invoke(key);
        var label = key switch
        {
            "Gold" => "Altın (Gram / Çeyrek / S1)",
            "Crypto" => "Kripto Paralar",
            "Forex" => "Döviz Kurları",
            "EquityUs" => "ABD & Yabancı Hisseler",
            "FundTefas" => "Yatırım Fonları (TEFAS)",
            "Etf" => "ETF / BYF",
            "BondSukuk" => "Tahvil, Bono & Sukuk",
            "DerivativeViop" => "VİOP & Türev Ürünler",
            "Commodity" => "Emtia & Değerli Madenler",
            "BesOks" => "BES & OKS",
            "Cash" => "Nakit & Vadesiz Hesaplar",
            "Crowdfunding" => "Kitle Fonlaması",
            "DepositsBesTab" => "Mevduat, KKM & BES Hesaplayıcı",
            "Liabilities" => "Borç & Krediler",
            "ApiSources" => "Veri Kaynakları & API",
            "EquityTr" => "BIST Hisse Pozisyonları",
            _ => "Varlıklarım",
        };
        return $"Varlıklarım → {label} bölümü açıldı.";
    }

    private async Task<string> BuyAssetAsync(AssistantIntent intent, CancellationToken ct)
    {
        if (portfolio is null)
        {
            return "Portföy alım–satım modülü şu anda bağlı değil.";
        }

        await portfolio.RefreshAsync(ct);
        var symbol = intent.Symbol ?? stocks.SelectedStock?.Symbol;
        if (string.IsNullOrWhiteSpace(symbol))
        {
            return "Hangi hisse veya varlığı almak istersiniz? Örnek: \"10 THYAO al\" veya \"5 gr altın al\".";
        }

        if (stocks.Stocks.Any(s => s.IsIndex && string.Equals(s.Symbol, symbol, StringComparison.OrdinalIgnoreCase)))
        {
            return $"{symbol} bir piyasa endeksidir; doğrudan alınıp satılamaz. Bir hisse veya varlık belirtin (ör. THYAO, XAU_GR, BTC).";
        }

        if (!portfolio.HasSavedCards)
        {
            PageRequested?.Invoke(4);
            return "Kart ile alım yapabilmek için önce Portföy ekranındaki 'Yeni Kart Kaydet' bölümünden kartınızı kaydetmelisiniz; Portföy sayfasını açtım.";
        }

        var qty = intent.Quantity ?? 1m;
        if (qty <= 0m)
        {
            return "Alım miktarı 0'dan büyük olmalıdır.";
        }

        if (!portfolio.TradableSymbols.Contains(symbol))
        {
            portfolio.TradableSymbols.Add(symbol);
        }

        portfolio.SelectBuyModeCommand.Execute(null);
        portfolio.SelectUseSavedCardForOrderCommand.Execute(null);
        portfolio.SelectedSymbol = symbol;
        portfolio.QuantityText = PortfolioViewModel.FormatEditableQuantity(qty);

        if (intent.Price is { } explicitPrice && explicitPrice > 0m)
        {
            portfolio.UnitPriceText = explicitPrice.ToString("0.00", Turkish);
        }
        else if (!PortfolioViewModel.TryParsePrice(portfolio.UnitPriceText, out _))
        {
            var resolved = await ResolveLivePriceTryAsync(symbol, ct);
            if (resolved is { } livePrice && livePrice > 0m)
            {
                portfolio.UnitPriceText = livePrice.ToString("0.00", Turkish);
            }
            else
            {
                return $"{symbol} için güncel fiyat bulunamadı. Birim fiyat belirterek yazabilirsiniz (ör. \"5 {symbol} 100 TL'den al\").";
            }
        }

        await portfolio.ExecuteTradeCommand.ExecuteAsync(null);
        if (portfolio.IsError)
        {
            return portfolio.FeedbackMessage ?? $"{symbol} alımı gerçekleştirilemedi.";
        }

        if (wealth is not null)
        {
            await wealth.RefreshAsync(ct);
        }

        return $"{portfolio.FeedbackMessage}\nGüncel Toplam Portföy: {portfolio.TotalValueText} (Varlık: {portfolio.HoldingsValueText}, Nakit: {portfolio.CashBalanceText}).";
    }

    private async Task<string> SellAssetAsync(AssistantIntent intent, CancellationToken ct)
    {
        if (portfolio is null)
        {
            return "Portföy alım–satım modülü şu anda bağlı değil.";
        }

        await portfolio.RefreshAsync(ct);
        if (portfolio.Positions.Count == 0)
        {
            return "Açık pozisyonunuz bulunmuyor; satılacak hisse veya varlık yok.";
        }

        PortfolioPositionItemViewModel? pos = null;
        if (!string.IsNullOrWhiteSpace(intent.Symbol))
        {
            pos = portfolio.Positions.FirstOrDefault(p => string.Equals(p.Symbol, intent.Symbol, StringComparison.OrdinalIgnoreCase));
            if (pos is null)
            {
                var owned = string.Join(", ", portfolio.Positions.Select(p => $"{p.Symbol} ({p.QuantityText})"));
                return $"Elinizde {intent.Symbol} bulunmuyor. Açık pozisyonlarınız: {owned}.";
            }
        }
        else if (intent.IsAllQuantity && portfolio.Positions.Count == 1)
        {
            pos = portfolio.Positions[0];
        }
        else if (stocks.SelectedStock is { } sel)
        {
            pos = portfolio.Positions.FirstOrDefault(p => string.Equals(p.Symbol, sel.Symbol, StringComparison.OrdinalIgnoreCase));
        }

        if (pos is null)
        {
            var owned = string.Join(", ", portfolio.Positions.Select(p => $"{p.Symbol} ({p.QuantityText})"));
            return $"Hangi varlığı satmak istersiniz? Açık pozisyonlarınız: {owned}.";
        }

        portfolio.PrepareSellPositionCommand.Execute(pos);
        if (!intent.IsAllQuantity && intent.Quantity is { } q && q > 0m)
        {
            portfolio.QuantityText = PortfolioViewModel.FormatEditableQuantity(q);
        }

        if (intent.Price is { } explicitPrice && explicitPrice > 0m)
        {
            portfolio.UnitPriceText = explicitPrice.ToString("0.00", Turkish);
        }

        await portfolio.ExecuteTradeCommand.ExecuteAsync(null);
        if (portfolio.IsError)
        {
            return portfolio.FeedbackMessage ?? $"{pos.Symbol} satışı gerçekleştirilemedi.";
        }

        if (wealth is not null)
        {
            await wealth.RefreshAsync(ct);
        }

        return $"{portfolio.FeedbackMessage}\nGüncel Nakit: {portfolio.CashBalanceText} · Toplam Portföy: {portfolio.TotalValueText} · {portfolio.RealizedPnlText}.";
    }

    private async Task<string> SummarizePortfolioAsync(CancellationToken ct)
    {
        if (portfolio is null)
        {
            return "Portföy modülü şu anda bağlı değil.";
        }

        await portfolio.RefreshAsync(ct);
        string netWorthPart = "";
        if (wealth is not null)
        {
            await wealth.EnsureLoadedAsync(ct);
            netWorthPart = $"\nNet Değer (Varlık − Borç): {wealth.NetWorthText} · Borçlar: {wealth.TotalLiabilitiesText}";
        }

        var lines = portfolio.Positions.Count == 0
            ? "Açık pozisyon yok."
            : "Açık pozisyonlar: " + string.Join(" | ", portfolio.Positions.Take(8).Select(p => $"{p.Symbol}: {p.QuantityText} adet ({p.MarketValueText}, {p.PnlText})"));

        return $"Portföy Özeti:\n• Toplam Portföy: {portfolio.TotalValueText}\n• Kullanılabilir Nakit: {portfolio.CashBalanceText}\n" +
               $"• Toplam Varlık Değeri: {portfolio.HoldingsValueText}\n• Toplam K/Z: {portfolio.TotalPnlText} ({portfolio.RealizedPnlText}){netWorthPart}\n{lines}";
    }

    private async Task<string> ListRecentTransactionsAsync(CancellationToken ct)
    {
        if (portfolio is null)
        {
            return "Portföy modülü şu anda bağlı değil.";
        }

        await portfolio.RefreshAsync(ct);
        if (portfolio.Transactions.Count == 0)
        {
            return "Kayıtlı alım–satım veya varlık işlemi bulunmuyor.";
        }

        var rows = portfolio.Transactions.Take(5)
            .Select(t => $"• {t.TimestampText} · {t.TypeText} {t.SymbolText} ×{t.QuantityText} → {t.TotalAmountText} ({t.PaymentMethodText})");
        return "Son 5 işleminiz:\n" + string.Join("\n", rows);
    }

    private string ListSavedCards()
    {
        if (portfolio is null)
        {
            return "Kart yönetimi şu anda bağlı değil.";
        }

        portfolio.Refresh();
        if (portfolio.SavedCards.Count == 0)
        {
            return "Sistemde kayıtlı kartınız yok. Portföy sayfasından yeni kart kaydedebilirsiniz.";
        }

        var list = string.Join("\n", portfolio.SavedCards.Select(c => $"• {c.Nickname} — {c.MaskedNumber} (SKT {c.ExpiryText})"));
        return $"Kayıtlı kartlarınız ({portfolio.SavedCards.Count}):\n{list}";
    }

    private string RequestPortfolioReset()
    {
        if (portfolio is null)
        {
            return "Portföy modülü şu anda bağlı değil.";
        }

        _pendingResetConfirmation = true;
        return "Portföyünüz ve tüm varlık işlemleriniz 0,00 TL'ye sıfırlanacak (kayıtlı kartlarınız korunur). Onaylamak için \"sıfırlamayı onayla\" yazın.";
    }

    private async Task<string> ConfirmPortfolioResetAsync(CancellationToken ct)
    {
        if (portfolio is null)
        {
            return "Portföy modülü şu anda bağlı değil.";
        }

        if (!_pendingResetConfirmation)
        {
            return RequestPortfolioReset();
        }

        _pendingResetConfirmation = false;
        await portfolio.ConfirmResetCommand.ExecuteAsync(null);
        if (wealth is not null)
        {
            await wealth.RefreshAsync(ct);
        }

        return portfolio.IsError
            ? (portfolio.FeedbackMessage ?? "Portföy sıfırlanamadı.")
            : $"Portföy 0,00 TL'ye sıfırlandı (kayıtlı kartlarınız korundu). Toplam Portföy: {portfolio.TotalValueText}.";
    }

    private async Task<string> DescribeWealthPriceAsync(string? symbol, CancellationToken ct)
    {
        if (wealthRepo is null)
        {
            return "Çoklu varlık fiyat veritabanı şu anda bağlı değil. Varlıklarım sayfasından fiyatları güncelleyebilirsiniz.";
        }

        await wealthRepo.EnsureSeedCatalogAsync(ct);
        var quotes = (await wealthRepo.GetAssetQuotesAsync(ct)).ToDictionary(q => q.Symbol, StringComparer.OrdinalIgnoreCase);
        var fxRates = (await wealthRepo.GetFxRatesAsync(ct)).ToDictionary(r => r.BaseCurrency, r => r.Rate, StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(symbol))
        {
            if (quotes.TryGetValue(symbol, out var q) && q.Price > 0m)
            {
                var nativeStr = !string.Equals(q.Currency, "TRY", StringComparison.OrdinalIgnoreCase)
                    ? string.Create(Turkish, $" ({q.Price:N2} {q.Currency})")
                    : "";
                return string.Create(Turkish, $"{q.Symbol} güncel fiyatı: {q.PriceTry:N2} TL{nativeStr} (kaynak: {q.Source}).");
            }

            if (fxRates.TryGetValue(symbol, out var rate) && rate > 0m)
            {
                return string.Create(Turkish, $"{symbol}/TRY güncel kuru: {rate:N4} TL.");
            }

            return $"{symbol} için henüz canlı fiyat çekilmemiş. \"Kurları güncelle\" yazarak TCMB, Yahoo ve BtcTurk verilerini çekebilirsiniz.";
        }

        var parts = new List<string>();
        foreach (var fxSym in new[] { "USD", "EUR", "GBP" })
        {
            if (fxRates.TryGetValue(fxSym, out var r) && r > 0m)
            {
                parts.Add(string.Create(Turkish, $"{fxSym}: {r:N2} TL"));
            }
            else if (quotes.TryGetValue(fxSym, out var fq) && fq.PriceTry > 0m)
            {
                parts.Add(string.Create(Turkish, $"{fxSym}: {fq.PriceTry:N2} TL"));
            }
        }

        foreach (var wSym in new[] { "XAU_GR", "XAU_CEYREK", "ALTIN.S1", "BTC", "ETH" })
        {
            if (quotes.TryGetValue(wSym, out var wq) && wq.PriceTry > 0m)
            {
                parts.Add(string.Create(Turkish, $"{wSym}: {wq.PriceTry:N2} TL"));
            }
        }

        return parts.Count == 0
            ? "Henüz canlı kur/altın/kripto fiyatı kayıtlı değil. \"Kurları güncelle\" yazarak çekebilirsiniz."
            : "Güncel piyasa özeti:\n• " + string.Join("\n• ", parts);
    }

    private async Task<string> ChangeWealthCurrencyAsync(string? currency, CancellationToken ct)
    {
        if (wealth is null)
        {
            return "Varlıklarım modülü şu anda bağlı değil.";
        }

        if (string.IsNullOrWhiteSpace(currency) || !wealth.BaseCurrencies.Contains(currency, StringComparer.OrdinalIgnoreCase))
        {
            return "Hangi para birimi? TRY, USD veya EUR belirtebilirsiniz (ör. \"para birimini USD yap\").";
        }

        var normalized = currency.ToUpperInvariant();
        wealth.SelectedBaseCurrency = normalized;
        await wealth.RefreshAsync(ct);
        PageRequested?.Invoke(5);
        return $"Varlıklarım baz para birimi {normalized} olarak ayarlandı. Güncel Net Değer: {wealth.NetWorthText}.";
    }

    private string CalculateTermDeposit(string? rawArgs)
    {
        decimal principal = 100_000m;
        decimal rate = 45m;
        int days = 32;
        decimal stopaj = 10m;

        if (!string.IsNullOrWhiteSpace(rawArgs))
        {
            var p = rawArgs.Split('|');
            if (p.Length == 4)
            {
                _ = decimal.TryParse(p[0], NumberStyles.Number, CultureInfo.InvariantCulture, out principal);
                _ = decimal.TryParse(p[1], NumberStyles.Number, CultureInfo.InvariantCulture, out rate);
                _ = int.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out days);
                _ = decimal.TryParse(p[3], NumberStyles.Number, CultureInfo.InvariantCulture, out stopaj);
            }
        }

        if (wealth is not null)
        {
            wealth.SimPrincipalText = principal.ToString("0.##", Turkish);
            wealth.SimAnnualRateText = rate.ToString("0.##", Turkish);
            wealth.SimDaysText = days.ToString(CultureInfo.InvariantCulture);
            wealth.SimWithholdingTaxText = stopaj.ToString("0.##", Turkish);
        }

        var calc = WealthCalculators.CalculateTermDepositNetReturn(principal, rate, days, stopaj);
        return string.Format(
            Turkish,
            "Vadeli Mevduat Hesabı ({0:N0} TL · %{1:0.##} · {2} gün · %{3:0.##} stopaj):\n• Brüt Faiz: {4:N2} TL\n• Stopaj Kesintisi: {5:N2} TL\n• Net Faiz: +{6:N2} TL\n• Vade Sonu Toplam: {7:N2} TL",
            calc.Principal, rate, days, stopaj, calc.GrossInterest, calc.WithholdingTax, calc.NetInterest, calc.MaturityTotal);
    }

    private static string CalculateBes(decimal? amountInput)
    {
        var amount = amountInput is > 0m ? amountInput.Value : 10_000m;
        var calc = WealthCalculators.CalculateBesSummary(amount, 30m);
        return string.Format(
            Turkish,
            "BES Hesabı (%30 Devlet Katkısı ile):\n• Katılımcı Tutarı: {0:N2} TL\n• Devlet Katkısı (+%30): +{1:N2} TL\n• Toplam BES Birikimi: {2:N2} TL",
            calc.ParticipantAmount, calc.StateContribution, calc.TotalAmount);
    }

    private async Task<string> ListLiabilitiesAsync(CancellationToken ct)
    {
        if (wealth is null)
        {
            return "Borç ve kredi modülü şu anda bağlı değil.";
        }

        await wealth.EnsureLoadedAsync(ct);
        if (wealth.Liabilities.Count == 0)
        {
            return "Kayıtlı kredi veya borcunuz bulunmuyor.";
        }

        var lines = wealth.Liabilities.Select(l => $"• {l.Title}: {l.PrincipalTryText} ({l.InstallmentInfoText}, {l.MonthlyText})");
        return $"Aktif borç ve kredileriniz (Toplam: {wealth.TotalLiabilitiesText}):\n" + string.Join("\n", lines);
    }

    private async Task<string> AddLiabilityAsync(AssistantIntent intent, CancellationToken ct)
    {
        if (wealth is null)
        {
            return "Borç ekleme modülü şu anda bağlı değil.";
        }

        if (intent.Quantity is not { } amount || amount <= 0m)
        {
            return "Borç tutarını belirterek yazabilirsiniz (ör. \"150000 TL 24 taksit konut kredisi ekle\").";
        }

        int installments = 12;
        string title = "Kredi / Borç";
        if (!string.IsNullOrWhiteSpace(intent.Argument))
        {
            var parts = intent.Argument.Split('|', 2);
            if (int.TryParse(parts[0], out var parsedInst) && parsedInst > 0)
            {
                installments = parsedInst;
            }
            if (parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]))
            {
                title = parts[1];
            }
        }

        await wealth.EnsureLoadedAsync(ct);
        wealth.LiabilityTitle = title;
        wealth.SelectedLiabilityCurrency = "TRY";
        wealth.LiabilityPrincipalText = amount.ToString("0.##", Turkish);
        wealth.LiabilityInstallmentsText = installments.ToString(CultureInfo.InvariantCulture);
        await wealth.AddLiabilityCommand.ExecuteAsync(null);
        return wealth.IsError
            ? (wealth.FeedbackMessage ?? "Borç kaydı eklenemedi.")
            : string.Create(Turkish, $"\"{title}\" ({amount:N2} TL, {installments} taksit) borç takvimine eklendi. Güncel Toplam Borç: {wealth.TotalLiabilitiesText}.");
    }

    private async Task<string> PayInstallmentAsync(CancellationToken ct)
    {
        if (wealth is null)
        {
            return "Borç ödeme modülü şu anda bağlı değil.";
        }

        await wealth.EnsureLoadedAsync(ct);
        if (wealth.Liabilities.Count == 0)
        {
            return "Ödenecek aktif kredi veya borç kaydı bulunmuyor.";
        }

        var first = wealth.Liabilities[0];
        await wealth.PayInstallmentCommand.ExecuteAsync(first);
        return wealth.IsError
            ? (wealth.FeedbackMessage ?? "Taksit ödenemedi.")
            : $"{wealth.FeedbackMessage} Kalan toplam borç: {wealth.TotalLiabilitiesText}.";
    }

    private async Task<string> CreateWalletAsync(string? walletName, CancellationToken ct)
    {
        if (wealth is null)
        {
            return "Cüzdan yönetimi şu anda bağlı değil.";
        }

        var name = string.IsNullOrWhiteSpace(walletName) ? "Özel Cüzdan" : walletName.Trim();
        await wealth.EnsureLoadedAsync(ct);
        wealth.NewPortfolioName = name;
        await wealth.CreatePortfolioCommand.ExecuteAsync(null);
        return wealth.IsError
            ? (wealth.FeedbackMessage ?? "Cüzdan oluşturulamadı.")
            : $"{wealth.FeedbackMessage} Varlıklarım sayfasından bu cüzdana işlem ekleyebilirsiniz.";
    }

    private async Task<string> SummarizeNewsAsync(AssistantIntent intent, CancellationToken ct)
    {
        if (Resolve(intent, "Hangi hissenin haberlerini soruyorsunuz?", out var stock) is { } problem)
        {
            return problem;
        }

        var news = await repository.GetRecentNewsAsync(stock.Symbol, 5, ct);
        if (news.Count == 0)
        {
            return $"{stock.Symbol} için kayıtlı haber başlığı yok. \"Verileri güncelle\" yazarak haberleri çekebilirsiniz.";
        }

        var daily = await repository.GetDailySentimentsAsync(stock.Symbol, DateOnly.FromDateTime(DateTime.Today.AddDays(-14)), ct);
        var sentimentNote = daily.Count > 0
            ? string.Create(Turkish, $"Son işlem günü ({daily[^1].TradingDay:dd.MM}) duygu skoru: {daily[^1].Score:+0.00;-0.00;0.00}")
            : "Günlük duygu skoru henüz hesaplanmamış";
        var lines = news.Take(4).Select(n => $"• [{n.PredictedLabel}] {n.Headline} ({n.Source})");
        return $"{stock.Symbol} son haberleri ({sentimentNote}):\n" + string.Join("\n", lines);
    }

    private string SetSentimentAxis(string? arg)
    {
        bool enable = !string.Equals(arg, "off", StringComparison.OrdinalIgnoreCase);
        chart.ShowSentimentAxis = enable;
        PageRequested?.Invoke(0);
        return enable
            ? "Grafikteki duygu skoru ekseni açıldı."
            : "Grafikteki duygu skoru ekseni gizlendi.";
    }

    private async Task<string> DescribeApiKeysAsync(CancellationToken ct)
    {
        string savedSummary = "";
        if (wealth is not null)
        {
            await wealth.EnsureLoadedAsync(ct);
            savedSummary = wealth.ApiConnections.Count > 0
                ? $"\nKayıtlı şifreli bağlantılarınız ({wealth.ApiConnections.Count}): " +
                  string.Join(", ", wealth.ApiConnections.Select(c => $"{c.ProviderName} ({c.ScopeText})"))
                : "\nHenüz eklediğiniz özel bir API anahtarı yok (ücretsiz açık kaynaklar aktif).";
        }

        return "API Key Mimarisi:\n" +
               "• Ücretsiz (Anahtarsız): TCMB XML (kurlar), Yahoo Finance (BIST/ABD/Altın/Emtia), BtcTurk/Binance (Kripto) zaten aktiftir.\n" +
               "• Sistem Anahtarları: TCMB_EVDS (TÜFE/faiz), MATRIKS (lisanslı canlı BIST), TWELVE_DATA (yedek ABD hisse), COINGECKO (kripto), EXCHANGERATE (yedek kur), OPEN_BANKING (vadesiz banka bakiyesi).\n" +
               "• Kullanıcı Borsa Anahtarı: Binance/BtcTurk/Paribu'dan sadece okuma (Read-Only) izniyle bakiye çekmek içindir; AES-256-GCM ile şifrelenir." +
               savedSummary;
    }

    private string DescribeProfile()
    {
        if (auth is null || !auth.IsAuthenticated)
        {
            return "Şu anda aktif oturum görünmüyor.";
        }

        PageRequested?.Invoke(3);
        return $"Aktif oturum: {auth.SidebarUserTitle} ({auth.CurrentUserEmail}). Profil ekranını açtım.";
    }

    private string RequestLogout()
    {
        if (auth is null)
        {
            return "Oturum yönetimi şu anda bağlı değil.";
        }

        _pendingLogoutConfirmation = true;
        return "Oturumunuz kapatılacak. Onaylamak için \"çıkışı onayla\" yazın.";
    }

    private string ConfirmLogout()
    {
        if (auth is null)
        {
            return "Oturum yönetimi şu anda bağlı değil.";
        }

        if (!_pendingLogoutConfirmation)
        {
            return RequestLogout();
        }

        _pendingLogoutConfirmation = false;
        auth.LogoutCommand.Execute(null);
        return "Oturumunuz kapatıldı.";
    }

    private async Task<decimal?> ResolveLivePriceTryAsync(string symbol, CancellationToken ct)
    {
        var stockClose = stocks.Stocks.FirstOrDefault(s => string.Equals(s.Symbol, symbol, StringComparison.OrdinalIgnoreCase))?.LastClose;
        if (stockClose.HasValue)
        {
            return stockClose.Value;
        }

        if (wealthRepo is null)
        {
            return null;
        }

        var quotes = await wealthRepo.GetAssetQuotesAsync(ct);
        var match = quotes.FirstOrDefault(q => string.Equals(q.Symbol, symbol, StringComparison.OrdinalIgnoreCase));
        if (match is not null && match.PriceTry > 0m)
        {
            return match.PriceTry;
        }

        var fx = await wealthRepo.GetFxRatesAsync(ct);
        var fxMatch = fx.FirstOrDefault(f => string.Equals(f.BaseCurrency, symbol, StringComparison.OrdinalIgnoreCase));
        return fxMatch is not null && fxMatch.Rate > 0m ? fxMatch.Rate : null;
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
