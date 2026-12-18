# Borsa Yön Tahmin

**Türkçe finansal haber duygu analizi, zaman serisi göstergeleri ve çoklu varlık portföy yönetimi sunan Avalonia + ML.NET masaüstü uygulaması.**

> **⚠ Sorumluluk Reddi:** Bu uygulama tamamen akademik ve simülasyon amaçlıdır; üretilen duygu skorları, yön tahminleri ve hesaplamalar **kesinlikle yatırım tavsiyesi değildir**.

---

## Ekran Görüntüleri

> **Not:** Aşağıdaki ekran görüntüleri otomatik arayüz çizim testleriyle oluşturulmuştur; gösterilen hisse fiyatları, haber örnekleri ve grafik değerleri test verisidir (gerçek canlı piyasa verisi değildir).

| Giriş Ekranı | Genel Bakış |
|---|---|
| ![Giriş Ekranı](assets/giris.png) | ![Genel Bakış](assets/genel-bakis.png) |
| **Model Karşılaştırma** | **Veri Kaynakları** |
| ![Model Karşılaştırma](assets/model-karsilastirma.png) | ![Veri Kaynakları](assets/veri-kaynaklari.png) |

---

## Temel Özellikler

### 1. Yerel Hesap, Misafir Girişi ve İsteğe Bağlı İki Aşamalı Doğrulama (QR 2FA)
- **Kayıt & Giriş:** Yerel hesap verileri `users.json` içinde PBKDF2-SHA256 özetleme ve rastgele salt ile saklanır; giriş ekranı döngüsel MJPEG arka plan videosuyla açılır. Varsayılan olarak (`Borsa:Auth:RequireTwoFactor = false`) kayıt ve giriş doğrudan uygulamayı açar.
- **Misafir Girişi:** Hesap açmadan *"Misafir olarak devam et"* düğmesiyle **Genel Bakış**, **Model Karşılaştırma**, **Veri Kaynakları** ve **Hesaplamalar** ekranları incelenebilir; kişisel veriye bağlı **Profil**, **Portföy** ve **Varlıklarım / API Anahtarları** ekranları hesap girişi ister.
- **İsteğe Bağlı veya Zorunlu QR 2FA:** Kullanıcılar istediklerinde **Profil** sayfasından Google veya Microsoft Authenticator için QR kod (`otpauth://totp/...`) ile 6 haneli TOTP doğrulamasını açabilir; `Borsa:Auth:RequireTwoFactor` ayarı `true` yapılırsa ilk kurulumda QR eşleştirmesi zorunlu olur.
- **Tek Kullanımlık Kurtarma Kodları:** 2FA etkinleştirildiğinde ve yenilendiğinde 8 adet tek kullanımlık `XXXX-XXXX` kurtarma kodu üretilir ve özetlenmiş hâlde saklanır; 2FA gizli anahtarları AES-256-GCM ile şifrelenir.
- **Profil Yönetimi:** Görünen ad, yatırımcı notu, varsayılan hisse seçimi, step-up doğrulamalı şifre değişikliği, 2FA/kurtarma kodu yönetimi ve tüm kullanıcı verilerini (yerel hesap, portföy, SQLite varlık ve borsa API bağlantıları) temizleyen hesap silme akışı.

### 2. İnteraktif Uygulama İçi Rehber
- İlk girişte *"Nasıl çalışır öğrenmek ister misiniz?"* istemiyle başlar veya üst çubuktaki **Rehber** düğmesinden her zaman açılabilir.
- 12 adımda hedef kontrolü ışıklandırmalı (spotlight) olarak vurgular ve `Enter` / `Sağ Ok` / `Sol Ok` / `Esc` tuşlarıyla gezilebilir.

### 3. BIST Hisse Takibi, Grafik ve Yapay Zekâ Tahmin Motoru
- **İzlenen BIST Sembolleri:** 15 hisse (`THYAO`, `ASELS`, `GARAN`, `AKBNK`, `BIMAS`, `TUPRS`, `KCHOL`, `EREGL`, `SAHOL`, `SISE`, `FROTO`, `TCELL`, `YKBNK`, `ISCTR`, `PGSUS`) ve `XU100` (BIST 100) endeksi.
- **Mum, Hacim & Duygu Ekseni Grafiği:** `1A`, `3A`, `6A`, `1Y` ve `2Y` zaman aralıkları; günlük mum ve hacim verilerinin üzerinde açılıp kapatılabilen günlük duygu skoru ekseni.
- **Türkçe Haber Duygu Analizi (Aşama 1):** Finans RSS (`BloombergHT`, `Anadolu Ajansı Ekonomi`, `Investing TR`), KAP ve GDELT kaynaklarından çekilen haberler `BistTradingCalendar` kurallarıyla (`18:00` sonrası, hafta sonları ve Türkiye resmî/dînî tatilleri bir sonraki işlem gününe) hizalanır; `ML.NET SdcaMaximumEntropy` modeliyle `Pozitif`, `Negatif` veya `Nötr` olarak etiketlenir ve günlük duygu skoru ($S_d = \frac{1}{N_d}\sum (P_{\text{poz}} - P_{\text{neg}})$) ile EMA3 hesaplanır.
- **Ertesi Gün Yön Tahmini (Aşama 2):** **Model A** (yalnızca fiyat, teknik göstergeler, SSA trendi ve XU100 getirisi) ile **Model B** (fiyat + günlük haber duygu skoru ve haber sayısı) `FastTree` / Walk-Forward doğrulama üzerinden karşılaştırılır; `Model Karşılaştırma` sayfasında doğruluk, F1, ROC AUC ve tahmin geçmişi grafiği sunulur.
- **Akıllı Uyarılar & Çevrimdışı Destek:** Oturum açıkken büyük günlük fiyat hareketleri, tahmin yönü değişimleri ve eski veri durumları için sağ üst bildirimleri gösterir; ağ kesildiğinde yerel SQLite veritabanından çalışmayı sürdürür.

### 4. Simülasyon Portföyü ve Çoklu Varlık Yönetimi (`Varlıklarım`)
- **Portföy & Kartla Alım–Satım:** Başlangıç nakdi `0 TL` olarak açılan simülasyon portföyünde kullanıcı ödeme kartı kaydedebilir, kayıtlı veya yeni kartla tüm varlık sınıflarında alım–satım yapabilir ve açık/gerçekleşen kâr/zararı takip edebilir (kart numaralarının yalnızca maskelenmiş son 4 hanesi yerel saklanır, CVV kaydedilmez).
- **14 Varlık Sınıfı:** Nakit & Vadesiz Hesaplar, Vadeli Mevduat & KKM, Döviz (`USD`, `EUR`, `GBP`, `CHF`), BIST Hisseleri, ABD & Yabancı Hisseler (`AAPL`, `MSFT`, `NVDA`, `AMZN`, `GOOGL`, `TSLA`), TEFAS Yatırım Fonları, ETF / BYF (`SPY`, `QQQ`, `VOO`), Tahvil/Bono/Sukuk, VİOP & Türev, Altın (`XAU_GR`, `XAU_CEYREK`, `XAU_TAM`, `ALTIN.S1`), Değerli Maden & Emtia, BES & OKS, Kripto Paralar (`BTC`, `ETH`, `USDT`, `USDC`, `SOL`, `AVAX`, `XRP`) ve Paya Dayalı Kitle Fonlaması (ayrıca özel varlık ekleme desteği).
- **Tarihî Kur Kilidi & Canlı Piyasa Senkronizasyonu:** Her işlem anındaki kur işlem satırına mühürlenir; net değer `TRY`, `USD` veya `EUR` cinsinden görüntülenir. TCMB günlük XML kurları, BtcTurk/Binance kripto fiyatları ve Yahoo Finance ABD hisse/emtia/altın verileri canlı çekilir.
- **Hesaplayıcılar, Borçlar ve API Kasası:** Net faiz/stopaj (Vadeli Mevduat & KKM) ve `%30` devlet katkısı (BES) hesaplayıcısı; çoklu döviz cinsinden borç ve kredi taksit takibi; sistem API anahtarları ve salt okunur (Read-Only) kullanıcı borsa anahtarları için AES-256-GCM şifreli yerel kasa.

### 5. Tam Kapsamlı Türkçe Asistan
- Doğal Türkçe komutlarla sayfa ve kategori geçişi, grafik aralığı/duygu ekseni kontrolü, canlı veri ve kur güncelleme, portföy kartıyla alım–satım, mevduat/BES/kredi işlemleri, fiyat/hacim/tahmin sorguları ve iki adımlı portföy sıfırlama işlemlerini yerel ML.NET niyet sınıflandırıcı (`IntentParser`) ile yürütür.

### 6. Veri Kaynakları ve Arşiv İçe Aktarma
- Üst çubuk ve `Veri Kaynakları` sayfası üzerinden canlı senkronizasyon ilerleme yüzdesi, kaynak bazında son çekim zamanı/hata durumu ve iptal kontrolü sağlar.
- CSV ve JSON biçimindeki geçmiş haber arşivlerini doğrudan içe aktarmayı destekler.

### 7. Hesaplamalar & Formüller
- `Hesaplamalar` sayfasında Türkçe duygu skoru ($S_d$, $\text{EMA}_3$, `18:00` takvim hizalaması), teknik göstergeler (`SMA`, `RSI₁₄`, volatilite, hacim oranı, 40 günlük SSA trendi), Model A/B yön tahmini metrikleri ve portföy/mevduat/BES/altın formülleri seçili hissenin canlı dökümüyle birlikte sunulur.

---

## Gereksinimler

- [.NET 10 SDK](https://dotnet.microsoft.com/) (`global.json`: `10.0.100`, `rollForward: latestFeature`)
- Masaüstü grafik arayüzü Windows, macOS (Apple Silicon / Intel) ve Linux üzerinde Avalonia ile çalışır.

---

## Kurulum ve Çalıştırma

### Masaüstü Uygulamasını Çalıştırma ve İlk Açılış
```bash
dotnet run --project src/BorsaTahmin.App
```

1. **İlk açılışta otomatik kurulum:** Kullanıcı veri klasörü boşsa (`Borsa__UserDataDirectory` ile özel klasör verilebilir) EF Core migration'ları otomatik uygulanır, 16 BIST sembolü (`Stocks`) eklenir ve paketin içindeki `models/` klasöründen eğitilmiş duygu/yön modelleri yüklenir.
2. **Giriş seçenekleri:**
   - **Misafir olarak devam et:** Hesap açmadan **Genel Bakış**, **Model Karşılaştırma**, **Veri Kaynakları** ve **Hesaplamalar** ekranlarını doğrudan inceleyebilirsiniz.
   - **Kayıt Ol / Giriş Yap:** E-posta ve şifreyle yerel hesap açıp **Portföy**, **Profil** (isteğe bağlı 2FA QR kurulumu dahil) ve **Varlıklarım** ekranlarını kullanabilirsiniz.
3. **Verileri çekme:** Üst çubuktaki **Verileri Güncelle** düğmesine veya `Veri Kaynakları` sayfasına tıklayarak Yahoo Finance, Finans RSS, KAP ve GDELT verilerini yerel `borsa.db` içine indirebilirsiniz.

### Derleme ve Tüm Testleri Çalıştırma
```bash
dotnet restore
dotnet build BorsaTahmin.sln --no-restore
dotnet test BorsaTahmin.sln --no-build
```

### Veri Senkronizasyonu ve Model Eğitimi (`BorsaTahmin.Trainer`)
```bash
# Yerel SQLite veritabanına fiyat, haber ve günlük duygu skorlarını çek
dotnet run --project src/BorsaTahmin.Trainer -- sync

# Aşama 1: Türkçe haber duygu modelini gerçek etiketlerle eğit (models/sentiment_model.zip)
# Not: data/labels altındaki *sentetik*.csv dosyaları varsayılan olarak atlanır (--include-synthetic ile dahil edilebilir).
dotnet run --project src/BorsaTahmin.Trainer -- train-sentiment --data data/labels --out models

# Aşama 2: Yerel SQLite veritabanından Model A ve Model B yön modellerini eğit
dotnet run --project src/BorsaTahmin.Trainer -- train-direction

# İsteğe bağlı: Sentetik BIST verisiyle yön modellerini hızlı eğit (--demo)
dotnet run --project src/BorsaTahmin.Trainer -- train-direction --demo
```

### Eğitilmiş Model Sonuçları ve Etiket Verisi Notu
- **Duygu Analizi Modeli (`models/sentiment_model.zip`):** Yalnızca gerçek finans RSS başlıklarından oluşan [`data/labels/eyup.csv`](data/labels/eyup.csv) (200 başlık: 170 eğitim / 30 test) ile eğitilmiştir. Test sonuçları: Doğruluk `%76,67`, Makro Doğruluk `%58,33`, Makro-F1 `0,6386`, Makro AUC `0,8323`.
- **Sentetik Örnek Dosyası:** [`data/labels/sentetik-ornekler.csv`](data/labels/sentetik-ornekler.csv) yapay üretilmiş örnek başlıklardan oluşur; **gerçek haber ve el etiketi değildir**, bu nedenle varsayılan model eğitiminden hariç tutulmuştur. Diğer ekip üyelerinin gerçek etiket dosyaları eklendikçe `train-sentiment` ile birleştirilebilir.
- **Yön Tahmin Modelleri (`models/direction_model_a.zip`, `models/direction_model.zip`):** 15 BIST hissesi (4879 eğitim / 1045 doğrulama / 1046 test satırı, 2026-09-10 .. 2026-12-17) üzerinde Model A ve Model B test doğruluğu `%55,26`, F1 `0,5000`, AUC `0,5519` olarak ölçülmüştür.

### Dağıtım Paketi Oluşturma
Uygulama `.zip` ve macOS `.app` paketlerini (`artifacts/` altında) self-contained olarak üretmek için:

- **macOS / Linux:**
  ```bash
  ./scripts/publish.sh              # osx-arm64 ve win-x64
  ./scripts/publish.sh osx-arm64    # yalnızca Apple Silicon macOS
  ```
- **Windows (PowerShell):**
  ```powershell
  ./scripts/publish.ps1             # win-x64
  ```

---

## Proje Yapısı

```text
borsa-yon-tahmin/
├── BorsaTahmin.sln
├── .env.example                       # İsteğe bağlı sistem API anahtarları şablonu
├── data/
│   └── labels/                        # Duygu etiketleme rehberi ve eğitim CSV dosyaları
├── models/                            # Uygulamaya gömülü eğitilmiş ML.NET modelleri ve metrik JSON'ları
├── scripts/                           # Self-contained paketleme betikleri (publish.sh, publish.ps1)
├── src/
│   ├── BorsaTahmin.Core/              # Varlıklar, çoklu varlık hesaplayıcıları, arayüz sözleşmeleri, ayarlar
│   ├── BorsaTahmin.Data/              # EF Core SQLite depoları, migration'lar, veri sağlayıcıları ve senkronizasyon
│   ├── BorsaTahmin.ML/                # Duygu analizi, teknik/SSA öznitelikleri, yön tahmini ve asistan niyet motoru
│   ├── BorsaTahmin.App/               # Avalonia MVVM masaüstü arayüzü, 2FA, rehber, portföy ve varlık ekranları
│   └── BorsaTahmin.Trainer/           # Veri senkronizasyonu ve model eğitimi komut satırı aracı
└── tests/
    └── BorsaTahmin.Tests/             # Core, Data, ML ve Headless Avalonia UI birim/entegrasyon testleri
```

---

## Yapılandırma ve Yerel Veri Konumları

- **Uygulama Ayarları:** [`src/BorsaTahmin.App/appsettings.json`](src/BorsaTahmin.App/appsettings.json) — izlenen BIST hisseleri, RSS beslemeleri, `18:00` haber kesim saati (`NewsCutoffTime`), isteğe bağlı 2FA (`Auth:RequireTwoFactor`), otomatik ekran yenileme süresi (`AutoRefreshSeconds`) ve akıllı uyarı eşikleri.
- **API Anahtarları:** Uygulama içi `Varlıklarım → API & Veri Kaynakları` sekmesinden AES-256-GCM ile şifreli olarak kaydedilebilir veya [`.env.example`](.env.example) içindeki ortam değişkenleriyle verilebilir. TCMB XML kurları, BtcTurk/Binance kripto fiyatları ve Yahoo Finance verileri anahtar olmadan çalışır.
- **Kapsam Dışı Modüller:** Kripto, döviz, yurt dışı hisse, TEFAS ve API anahtarı ekranlarını içeren `Varlıklarım` modülü [`src/BorsaTahmin.App/appsettings.json`](src/BorsaTahmin.App/appsettings.json) içinde `"Features": { "Wealth": false }` yapılarak gizlenebilir.
- **Kullanıcı Veri Klasörü** (`UserDataDirectory` boş bırakıldığında işletim sistemi standart uygulama veri klasörü kullanılır):
  - **macOS:** `~/Library/Application Support/BorsaTahmin/`
  - **Windows:** `%LocalAppData%\BorsaTahmin\`
  - **Linux:** `~/.local/share/BorsaTahmin/`

  Bu klasörde yerel SQLite veritabanı (`borsa.db`), şifreli kullanıcı/kart kayıtları (`users.json`, `portfolios.json`), anahtar dosyaları, kullanıcıya özel eğitilmiş modeller (`models/`) ve günlük kayıtları (`logs/borsatahmin-yyyyMMdd.log`) tutulur.

---

## Proje Durumu

| Modül | Sorumlu | Durum |
|---|---|---|
| Sistem altyapısı, ana pencere, grafik, hata yönetimi, yardım asistanı, akıllı uyarılar | Eyüp Sansar | ✅ Tamamlandı |
| Veri toplama, SQLite migration'lar, işlem günü takvimi, KAP/GDELT/RSS sağlayıcıları | Alperen Sezen | ✅ Kod tamamlandı |
| Türkçe haberlerde duygu analizi (1. aşama) | Kadir Efe Üçgün | 🟡 Kod ve rehber hazır (gerçek ekip etiketleri ve rehber onayı bekleniyor) |
| Zaman serisi ve yön tahmini, Model A / B (2. aşama) | Ali Aydın | 🟡 Kod ve model hattı hazır (yeni ekip etiketleriyle yeniden değerlendirme bekleniyor) |

**Ekip tarafından tamamlanacak kalan adımlar:**
- Ali, Alperen ve Kadir'in kendi gerçek haber etiketlerini (`data/labels/<isim>.csv`) hazırlaması.
- Gerçek haberlerden oluşturulan `data/labels/ortak-50.csv` üzerinde 50 başlıkta iki kişilik çapraz kontrol yapılması (`BorsaTahmin.Trainer agreement`).
- Etiketleme rehberinin (`data/labels/etiketleme-rehberi.md`) Kadir ve ekip tarafından onaylanması.
- Dönem raporu, sunum slaytları ve 3–5 dakikalık demo videosunun hazırlanması.
- Teslim öncesi GitHub depo ayarlarından `main` dal korumasının (ALT-10) yeniden etkinleştirilmesi.

---

## Bilinen Sınırlamalar

- **Sentetik örnek başlıklar:** `data/labels/sentetik-ornekler.csv` (eski `kadir.csv`) dosyasındaki 200 başlık yapay üretilmiş örneklerden oluşur; **gerçek haber ve el etiketi değildir**. Varsayılan duygu eğitiminden ayrılmıştır; ekip üyelerinin gerçek etiketleri eklendikçe duygu ve yön modelleri yeniden eğitilmelidir.
- **KAP ve GDELT veri kaynakları:** KAP bildirim servisi (`kap.org.tr`) zaman zaman erişim/başlık kısıtları nedeniyle yanıt vermeyebilmektedir (bu durumda diğer kaynaklar durdurulmaz ve `Veri Kaynakları` sayfasında uyarı gösterilir). GDELT ise sık isteklerde HTTP 429 hız sınırı uygular; istemci istekler arası bekleme ve `Retry-After` geri çekilmesiyle sınırlandırılmıştır.
- **Şifreleme anahtarı konumu:** 2FA gizli anahtarları ve borsa API anahtarları AES-256-GCM ile şifrelenmektedir; ancak yerel `auth-master.key` ve `wealth-master.key` dosyaları veritabanıyla (`borsa.db`) aynı kullanıcı veri klasöründe saklandığından, aynı kullanıcı hesabına tam dosya erişimi olan süreçlere karşı macOS Keychain / Windows DPAPI koruması henüz uygulanmamıştır.
- **Kapsam dışı varlık ekranları:** Çoklu varlık (`Varlıklarım`: kripto, döviz, yurt dışı hisse, TEFAS, API kasası) modülü temel gereksinim belgesi kapsamı dışında geliştirilmiştir; demo sırasında yalnızca BIST kapsamını göstermek için `"Features": { "Wealth": false }` ayarıyla kapatılabilir.
