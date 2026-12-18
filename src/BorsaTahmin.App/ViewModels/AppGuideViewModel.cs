using BorsaTahmin.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BorsaTahmin.App.ViewModels;

public sealed record GuideStep(
    string Id,
    string Badge,
    string Title,
    string Description,
    int PageIndex,
    string TargetElementName);

/// <summary>
/// İlk girişte "Nasıl çalışır öğrenmek ister misiniz?" diye soran ve Enter tuşuyla
/// uygulamanın tüm ekranlarını adım adım, hedefli ışıklandırmayla (spotlight) gezdiren rehber ViewModel'i.
/// </summary>
public sealed partial class AppGuideViewModel : ObservableObject
{
    private readonly IUserSettingsStore? _settingsStore;

    public AppGuideViewModel(IUserSettingsStore? settingsStore = null)
    {
        _settingsStore = settingsStore;
    }

    public IReadOnlyList<GuideStep> Steps { get; } =
    [
        new(
            "sidebar",
            "1 · Navigasyon & Varlıklar",
            "Sol Menü ve Varlık Ağacı",
            "Genel Bakış, Model Karşılaştırma, Veri Kaynakları, Profil, Portföy ve Varlıklarım sayfalarına buradan geçebilirsiniz. Alt bölümde BIST hisseleri, fonlar, döviz, altın ve kripto kategorileri listelenir.",
            PageIndex: 0,
            TargetElementName: "GuideTargetSidebarNav"),
        new(
            "ticker",
            "2 · Canlı Şerit",
            "Hızlı Hisse Seçimi",
            "Üst şeritten BIST hisselerinin son kapanış fiyatını, günlük yüzdelik değişimini ve 30 günlük mini trendini görebilir; bir hisseye tıklayarak grafiği ve haberleri anında değiştirebilirsiniz.",
            PageIndex: 0,
            TargetElementName: "GuideTargetTicker"),
        new(
            "chart",
            "3 · Teknik & Duygu Grafiği",
            "Mum Grafiği ve Duygu Ekseni",
            "Seçili hissenin fiyat hareketlerini 1A–2Y aralığında mum grafiği olarak incelersiniz. Sağ üstteki 'Duygu ekseni' açıkken günlük haber duygu skorları grafikte aynı zaman çizgisinde görünür.",
            PageIndex: 0,
            TargetElementName: "GuideTargetChart"),
        new(
            "news",
            "4 · Doğal Dil İşleme",
            "Haberler ve Türkçe Duygu Analizi",
            "Finans RSS, KAP ve GDELT kaynaklarından gelen başlıklar eğitilmiş ML modeliyle Pozitif, Negatif veya Nötr olarak sınıflandırılır ve son 5 işlem gününün duygu trendi özetlenir.",
            PageIndex: 0,
            TargetElementName: "GuideTargetNews"),
        new(
            "prediction",
            "5 · Yapay Zeka Tahmini",
            "Ertesi Gün Yön Tahmini",
            "Model A (yalnızca fiyat ve teknik göstergeler) ile Model B'nin (fiyat + günlük haber duygu skoru) bir sonraki işlem günü için ürettiği Yükseliş/Düşüş olasılıklarını buradan karşılaştırırsınız.",
            PageIndex: 0,
            TargetElementName: "GuideTargetPrediction"),
        new(
            "sync",
            "6 · Veri Kaynakları",
            "Canlı Verileri Güncelle",
            "Üst çubuktaki 'Verileri Güncelle' düğmesi BIST fiyatlarını ve güncel finans haberlerini yerel SQLite veritabanına çeker; Veri Kaynakları sayfasında her kaynağın durumu ve arşiv içe aktarma araçları bulunur.",
            PageIndex: 2,
            TargetElementName: "GuideTargetSyncButton"),
        new(
            "models",
            "7 · Model Performansı",
            "Model Karşılaştırma ve Geçmiş",
            "Test dönemindeki Doğruluk, F1 ve ROC AUC metriklerini, duygu skorunun tahmin kalitesine katkısını (Model B − Model A) ve hisse bazında geçmiş tahmin başarısını burada incelersiniz.",
            PageIndex: 1,
            TargetElementName: "GuideTargetMainContent"),
        new(
            "portfolio",
            "8 · Alım & Satım Simülasyonu",
            "Portföy ve Kartla İşlem",
            "Sisteme kartınızı kaydedip tüm varlık sınıflarında simülasyon alım–satım yapabilirsiniz. Gerçekleşen ve açık pozisyon kâr/zararınız ile nakit akışınız otomatik hesaplanır.",
            PageIndex: 4,
            TargetElementName: "GuideTargetMainContent"),
        new(
            "wealth",
            "9 · Çoklu Varlık Defteri",
            "Varlıklarım, Mevduat, BES & Borç",
            "BIST ve ABD hisseleri, TEFAS fonları, döviz, altın/emtia, kripto, vadeli mevduat/BES hesaplayıcısı ve kredi taksitlerinizi tek net değer özeti altında takip edebilirsiniz.",
            PageIndex: 5,
            TargetElementName: "GuideTargetMainContent"),
        new(
            "profile",
            "10 · Hesap & 2FA Güvenliği",
            "Profil ve Authenticator Koruması",
            "Ad soyad ve varsayılan hissenizi düzenleyebilir, şifrenizi güncelleyebilir, QR 2FA ayarlarınızı yönetebilir ve tek kullanımlık kurtarma kodlarınızı yenileyebilirsiniz.",
            PageIndex: 3,
            TargetElementName: "GuideTargetMainContent"),
        new(
            "methodology",
            "11 · Matematik & Metodoloji",
            "Hesaplamalar & Formüller",
            "Günlük duygu skoru S_d, EMA₃, teknik göstergeler, SSA trendi, yön tahmini metrikleri ve portföy/mevduat/BES K/Z formüllerini seçili hissenin canlı dökümüyle birlikte buradan inceleyebilirsiniz.",
            PageIndex: 6,
            TargetElementName: "GuideTargetMainContent"),
        new(
            "assistant",
            "12 · Akıllı Asistan",
            "Sohbet Botu ile Hızlı İşlem",
            "Sağ alttaki sohbet düğmesinden 'THYAO grafiğini aç', '10 adet ASELS al' veya 'BIST 100 tahminini göster' gibi doğal Türkçe komutlarla uygulamanın tüm özelliklerini kullanabilirsiniz.",
            PageIndex: 0,
            TargetElementName: "AssistantFab"),
    ];

    public Action<int>? PageNavigationRequested { get; set; }

    public Action? SpotlightRefreshRequested { get; set; }

    public int TotalSteps => Steps.Count;

    [ObservableProperty]
    private bool _isVisible;

    [ObservableProperty]
    private bool _isPromptPhase;

    [ObservableProperty]
    private bool _isTourPhase;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(StepCounterText),
        nameof(ProgressPercent),
        nameof(CurrentBadge),
        nameof(CurrentTitle),
        nameof(CurrentDescription),
        nameof(ActiveTargetName),
        nameof(CanGoBack),
        nameof(NextButtonText))]
    private int _currentStepIndex;

    public GuideStep CurrentStep => Steps[Math.Clamp(CurrentStepIndex, 0, Steps.Count - 1)];

    public string StepCounterText => $"Adım {CurrentStepIndex + 1} / {TotalSteps}";

    public double ProgressPercent => TotalSteps == 0 ? 0 : (CurrentStepIndex + 1) * 100.0 / TotalSteps;

    public string CurrentBadge => CurrentStep.Badge;

    public string CurrentTitle => CurrentStep.Title;

    public string CurrentDescription => CurrentStep.Description;

    public string ActiveTargetName => IsTourPhase ? CurrentStep.TargetElementName : string.Empty;

    public bool CanGoBack => IsTourPhase && CurrentStepIndex > 0;

    public string NextButtonText => CurrentStepIndex >= TotalSteps - 1 ? "Bitir (Enter)" : "İleri (Enter)";

    /// <summary>Kullanıcı ilk kez giriş yaptığında henüz rehberi görmediyse karşılama sorusunu gösterir.</summary>
    public void ShowPromptIfFirstTime()
    {
        var seen = _settingsStore?.Load().HasSeenGuide ?? true;
        if (seen)
        {
            return;
        }

        OpenPrompt();
    }

    /// <summary>Oturum kapatıldığında rehber katmanını ayar değiştirmeden geçici olarak gizler.</summary>
    public void HideTemporary()
    {
        IsVisible = false;
        IsPromptPhase = false;
        IsTourPhase = false;
        SpotlightRefreshRequested?.Invoke();
    }

    [RelayCommand]
    public void OpenPrompt()
    {
        CurrentStepIndex = 0;
        IsTourPhase = false;
        IsPromptPhase = true;
        IsVisible = true;
        SpotlightRefreshRequested?.Invoke();
    }

    [RelayCommand]
    private void AcceptTour()
    {
        IsPromptPhase = false;
        IsTourPhase = true;
        IsVisible = true;
        ApplyStep(0);
    }

    [RelayCommand]
    private void NextStep()
    {
        if (!IsVisible)
        {
            return;
        }

        if (IsPromptPhase)
        {
            AcceptTour();
            return;
        }

        if (!IsTourPhase)
        {
            return;
        }

        if (CurrentStepIndex + 1 >= Steps.Count)
        {
            CompleteAndPersistSeen();
            return;
        }

        ApplyStep(CurrentStepIndex + 1);
    }

    [RelayCommand]
    private void PreviousStep()
    {
        if (!IsVisible || !IsTourPhase || CurrentStepIndex <= 0)
        {
            return;
        }

        ApplyStep(CurrentStepIndex - 1);
    }

    [RelayCommand]
    private void SkipOrClose() => CompleteAndPersistSeen();

    private void ApplyStep(int index)
    {
        CurrentStepIndex = Math.Clamp(index, 0, Steps.Count - 1);
        OnPropertyChanged(nameof(ActiveTargetName));
        PageNavigationRequested?.Invoke(CurrentStep.PageIndex);
        SpotlightRefreshRequested?.Invoke();
    }

    private void CompleteAndPersistSeen()
    {
        IsVisible = false;
        IsPromptPhase = false;
        IsTourPhase = false;
        OnPropertyChanged(nameof(ActiveTargetName));
        SpotlightRefreshRequested?.Invoke();

        if (_settingsStore is null)
        {
            return;
        }

        var settings = _settingsStore.Load();
        if (!settings.HasSeenGuide)
        {
            settings.HasSeenGuide = true;
            _settingsStore.Save(settings);
        }
    }
}
