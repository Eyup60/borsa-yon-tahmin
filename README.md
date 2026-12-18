# Borsa Yön Tahmin Sistemi

**Finansal Haber Duygu Analizi ve Zaman Serisi ile Borsa Yön Tahmin Sistemi**
İleri Programlama (BM201) dersi, Grup 11 projesi.

> ⚠ Bu bir akademik çalışmadır. Uygulamanın tahminleri **yatırım tavsiyesi değildir**.

![Uygulamanın ana penceresi](assets/ana-pencere.png)
<sub>Ana pencere. Fiyatlar ve haber başlıkları gerçek değil, test için üretilmiş örnek verilerdir; modeller henüz eğitilmediği için tahmin kartı boştur.</sub>

---

## Bu proje ne yapıyor?

Borsa İstanbul'da işlem gören 15 hisse (**THYAO, ASELS, GARAN, AKBNK, BIMAS, TUPRS, KCHOL, EREGL, SAHOL, SISE, FROTO, TCELL, YKBNK, ISCTR, PGSUS**) ve **BIST 100** endeksi için
**ertesi işlem gününde fiyatın yükselip düşeceğini** tahmin eden bir masaüstü uygulamasıdır.

Yalnızca geçmiş fiyat grafiklerine bakan modeller, piyasayı bir anda etkileyen ekonomik haberleri ve şirket
açıklamalarını göremez. Bu proje haber başlıklarının olumlu mu olumsuz mu olduğunu da hesaba katar ve şu soruyu
cevaplamayı amaçlar:

> **Haberlerin duygusunu eklemek, yalnızca fiyata dayanan tahmini iyileştirir mi?**

Bunun için aynı veriyle iki model eğitilip karşılaştırılır:
- **Model A** yalnızca fiyat verisini kullanır.
- **Model B** fiyat verisine ek olarak haberlerden çıkarılan günlük duygu skorunu kullanır.

## Nasıl çalışır?

```mermaid
flowchart LR
    F["Günlük fiyatlar<br/>(Yahoo Finance)"] --> DB[("Yerel veritabanı<br/>SQLite")]
    H["Haber başlıkları<br/>(GDELT, KAP, RSS)"] --> DB
    DB --> D["1. aşama: Duygu modeli<br/>başlık → olumlu / olumsuz / nötr"]
    D --> S["Günlük duygu skoru"]
    DB --> G["Teknik göstergeler<br/>(hareketli ortalama, RSI, trend)"]
    G --> A["Model A<br/>yalnızca fiyat"]
    G --> B["Model B<br/>fiyat + duygu"]
    S --> B
    A --> UI["Masaüstü arayüz"]
    B --> UI
```

1. **Veri toplama:** Günlük fiyatlar ve Türkçe haber başlıkları bilgisayardaki yerel veritabanına kaydedilir.
   Borsa 18:00'de kapandığı için 18:00'den sonra, hafta sonu ya da tatilde yayımlanan bir haber **bir sonraki
   işlem gününe** sayılır. Böylece model, bir günün tahmininde o günden sonra çıkan haberi "görmüş" olmaz.
2. **Duygu analizi (1. aşama):** Ekibin elle etiketlediği 600–800 haber başlığıyla eğitilen bir ML.NET modeli,
   her başlık için olumlu, olumsuz ve nötr olasılıklarını verir. Bir hissenin o günkü haberlerinin
   (olumlu − olumsuz) ortalaması **günlük duygu skorudur**; −1 ile +1 arasındadır.
3. **Yön tahmini (2. aşama):** Hareketli ortalama, RSI ve trend gibi göstergeler (Model A) ya da bunlara ek
   olarak duygu skoru (Model B) kullanılarak ertesi günün yönü tahmin edilir. İki model, uygulamanın
   **Model Karşılaştırma** sayfasında doğruluk, F1 ve AUC ölçütleriyle karşılaştırılır.
4. **Arayüz:** Sonuçlar Windows ve macOS'ta çalışan bir masaüstü uygulamasında tek ekranda gösterilir.

## Uygulamada neler var?

| Bölüm | Ne gösterir |
|---|---|
| Hisse listesi ve üst şerit | Her hissenin son kapanışı, günlük değişimi ve son 30 günün mini grafiği |
| Fiyat grafiği | Mum (açılış, yüksek, düşük, kapanış) ve hacim grafiği; 1 ay – 2 yıl aralıkları, yakınlaştırma, fareyle günün değerleri |
| Haberler | Seçili hissenin haber başlıkları, duygu etiketleri ve günlük duygu skoru |
| Tahmin kartı | Ertesi gün için yön (▲ / ▼), olasılık ve Model A / B tahminleri |
| Model Karşılaştırma | İki modelin başarı ölçütleri |
| Veri Kaynakları | Verileri güncelleme ve her kaynağın son durumu |
| Yardım asistanı | Sağ alttaki düğme; aşağıda anlatılıyor |
| Akıllı uyarılar | Büyük fiyat hareketi, tahmin yönünün değişmesi ya da verilerin eskimesi durumunda sağ üstte bildirim |
| Çevrimdışı çalışma | İnternet yokken uygulama kayıtlı verilerle çalışmaya devam eder ve bunu üst çubukta belirtir |

### Yardım asistanı

<img src="assets/asistan.png" alt="Yardım asistanı" width="360" align="right">

Sağ alttaki düğmeyle açılan asistana Türkçe yazılabilir. Örnekler:

- **Gezinme:** "ASELS'i göster", "grafiği 1 yıla al", "model karşılaştırmayı aç"
- **Fiyatlar:** "THYAO son kapanış ne?", "GARAN son 3 ayda ne kadar değişti?", "bugün en çok yükselen hangisi?"
- **Kavramlar:** "hisse senedi nedir?", "RSI nedir?", "duygu skoru nasıl hesaplanıyor?", "KAP nedir?"
- **Uygulama:** "grafik nasıl okunur?", "veriler nereden geliyor?", "internet yokken çalışır mı?"

Asistan internete bağlanmaz, hesap istemez ve büyük bir dil modeli kullanmaz. Mesajı bilgisayarda çalışan
küçük bir ML.NET modeli ve birkaç kuralla anlar. Yatırım tavsiyesi vermez, yazışmaları kaydetmez. Bildiği konular
ve cevapları [`intents.json`](src/BorsaTahmin.ML/Assistant/intents.json) dosyasındadır.

<br clear="right">

## Proje durumu

Proje dört modülden oluşur; her ekip üyesi bir modülden sorumludur. Modüller tamamlandıkça bu tablo güncellenir.

| Modül | Sorumlu | Durum |
|---|---|---|
| Sistem altyapısı, ana pencere, grafik, hata yönetimi, yardım asistanı, akıllı uyarılar | Eyüp Sansar | ✅ Tamamlandı |
| Veri toplama, veritabanı, işlem günü hizalama | Alperen Sezen | 🟡 İlk sürüm eklendi |
| Türkçe haberlerde duygu analizi (1. aşama) | Kadir Efe Üçgün | 🟡 İlk sürüm eklendi |
| Zaman serisi ve yön tahmini, Model A / B (2. aşama) | Ali Aydın | 🟡 İlk sürüm eklendi |

Uygulama ilk açıldığında veritabanı boştur:
- Fiyatları ve haber başlıklarını çekmek için sol menüden **Veri Kaynakları → Verileri Güncelle** seçilir
  (internet gerekir). Ardından grafik, hisse listesi ve haber paneli dolar.
- Modeller eğitilene kadar tahmin kartında "Model yüklü değil" yazar ve haber başlıkları "Nötr" görünür;
  alt çubukta modellerin durumu görünür.

### Modelleri eğitmek

Haber etiketleri duygu modeliyle, tahmin kartı ve Model Karşılaştırma sayfası yön modelleriyle dolar:

```bash
dotnet run --project src/BorsaTahmin.Trainer -- train-sentiment --data data/labels --out models
```

```bash
dotnet run --project src/BorsaTahmin.Trainer -- train-direction --data <özellik-matrisi.csv>
```

`train-direction` için `--data` verilmezse araç **yapay (sentetik) demo verisiyle** eğitir. Bu yalnızca akışın çalıştığını göstermek
içindir; çıkan doğruluk değerleri gerçek piyasa sonucu değildir. Modeller ve ölçütler, aşağıdaki veri klasörünün
`models/` alt klasörüne yazılır (`--out <klasör>` ile değiştirilebilir).

## Nasıl çalıştırılır?

Uygulama **Windows 10/11 (64 bit)** ve **macOS 12 ve üstünde** çalışır. Üç yol vardır; en kolayı birincisidir.

### 1. Hazır paket (kurulum gerekmez, önerilen)

Hazır paketin içinde .NET de bulunur; bilgisayarda .NET ya da Visual Studio kurulu olması gerekmez.

- **Windows:** `BorsaTahmin-win-x64.zip` dosyasını bir klasöre çıkarın ve `BorsaTahmin.App.exe`'yi çalıştırın.
  Uygulama dijital olarak imzalı olmadığı için Windows "Bilgisayarınız korundu" uyarısı gösterebilir:
  **Ek bilgi → Yine de çalıştır**.
- **macOS:** `BorsaTahmin-osx-arm64.app` uygulamasına ilk açılışta sağ tıklayıp **Aç**'ı seçin.

Paketler kaynak koddan şu komutlarla üretilir (sonuç `artifacts/` klasörüne yazılır):

```powershell
./scripts/publish.ps1          # Windows'ta: Windows paketi
```

```bash
./scripts/publish.sh           # macOS/Linux'ta: macOS ve Windows paketleri
```

### 2. Visual Studio 2026 ile (Windows)

1. [Visual Studio 2026](https://visualstudio.microsoft.com/) kurulumunda **".NET masaüstü geliştirme"** iş yükünü seçin
   (.NET 10 SDK bununla gelir).
2. Bu depoyu indirin ve `BorsaTahmin.sln` dosyasını açın.
3. Solution Explorer'da **BorsaTahmin.App** projesine sağ tıklayıp **Set as Startup Project**'i seçin.
4. **F5** ile çalıştırın.

> **Visual Studio 2022 bu projeyi açamaz:** Proje .NET 10 kullanıyor, VS 2022 ise .NET 10'u desteklemiyor.
> VS 2022 kullanıyorsanız 1. ya da 3. yolu kullanın.

### 3. Komut satırı ile (Windows ve macOS)

[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)'yı kurun, sonra:

```bash
git clone https://github.com/Eyup60/borsa-yon-tahmin.git
cd borsa-yon-tahmin
dotnet run --project src/BorsaTahmin.App
```

Testleri çalıştırmak için:

```bash
dotnet test
```

JetBrains Rider kullanıyorsanız `BorsaTahmin.sln`'yi açıp **BorsaTahmin.App** yapılandırmasını çalıştırmanız yeterlidir.

## Ayarlar ve dosyaların yeri

| Ne | Nerede |
|---|---|
| Takip edilen hisseler, uyarı eşikleri, haber kesim saati (18:00), RSS adresleri, model klasörü | `src/BorsaTahmin.App/appsettings.json` |
| Veritabanı, eğitilmiş modeller, günlükler | Windows: `%LOCALAPPDATA%\BorsaTahmin\` · macOS: `~/Library/Application Support/BorsaTahmin/` |
| Günlük (log) dosyaları | Yukarıdaki klasörde `logs/borsatahmin-yyyyMMdd.log`; 14 günden eskileri silinir |

Veri klasörünü değiştirmek için `Borsa__UserDataDirectory` ortam değişkeni kullanılabilir.
API anahtarları koda ve depoya yazılmaz; .NET'in "user secrets" özelliğiyle bilgisayarda saklanır:

```bash
dotnet user-secrets set "<AyarAdı>" "<anahtar>" --project src/BorsaTahmin.App
```

## Veri, lisans ve gizlilik

- **Fiyatlar:** Yahoo Finance; yalnızca eğitim amacıyla ve bilgisayarda yerel olarak kullanılır.
- **Haberler:** Finans RSS kaynakları (BloombergHT, Anadolu Ajansı, Investing) ve GDELT (açık veri). Haberlerin yalnızca **başlığı, tarihi, kaynağı ve bağlantısı** saklanır; haber metni ve sosyal medya verisi kullanılmaz (KVKK).
- **Makro veriler:** TCMB EVDS (planlanıyor; ücretsiz API anahtarıyla).
- Uygulama kişisel veri toplamaz ve hesap istemez. Ham veriler ve veritabanı dosyası depoya eklenmez.
- **Etiketli başlıklar:** Duygu modelini eğitmek için ekibin elle etiketlediği başlıklar `data/labels/` altında tutulur
  (yalnızca başlık metni ve etiket). Etiketleme kuralları aynı klasördeki [etiketleme rehberinde](data/labels/etiketleme-rehberi.md).

## Proje yapısı

```
src/
  BorsaTahmin.Core      Ortak veri modelleri, arayüzler (interface) ve ayarlar
  BorsaTahmin.Data      Veri toplama, SQLite veritabanı (EF Core), işlem günü hizalama
  BorsaTahmin.ML        Duygu ve yön modelleri, model yükleme, asistanın niyet modeli
  BorsaTahmin.Trainer   Modelleri eğitip kaydeden konsol aracı
  BorsaTahmin.App       Avalonia masaüstü arayüzü (MVVM)
tests/
  BorsaTahmin.Tests     Birim ve arayüz testleri (xUnit)
scripts/                Paketleme betikleri
assets/                 README görselleri
```

Modüller birbirine doğrudan değil, `BorsaTahmin.Core`'daki ortak arayüzler üzerinden bağlanır (bağımlılık
enjeksiyonu). Bu sayede her ekip üyesi kendi modülünü diğerlerini beklemeden geliştirebilir.

**ViewModel'lerin yaşam süresi:** ViewModel'ler tek örnek (singleton) olarak kaydedilir. Uygulamada tek bir ana
pencere vardır ve paneller birbirine `WeakReferenceMessenger` mesajlarıyla bağlıdır; her çağrıda yeni bir ViewModel
oluşturmak (transient) mesaj aboneliklerini çoğaltır ve seçili hisse, grafik aralığı gibi panel durumlarını kaybettirirdi.
Veritabanı bağlamı ise her işlemde `IDbContextFactory` ile kısa ömürlü oluşturulur.

## Kullanılan teknolojiler

- **C# / .NET 10**
- **Avalonia UI 12:** Windows ve macOS'ta çalışan masaüstü arayüzü, MVVM deseni (CommunityToolkit.Mvvm)
- **ScottPlot 5:** Mum ve hacim grafikleri
- **ML.NET 5:** Duygu modeli (SdcaMaximumEntropy), yön modelleri (FastTree), trend (ForecastBySsa)
- **Entity Framework Core + SQLite:** Yerel veritabanı
- **xUnit:** Testler; GitHub Actions her değişiklikte projeyi Linux ve Windows'ta derleyip test eder

## Bilinen sınırlamalar

- Hazır paketler dijital olarak imzalı değildir; ilk açılışta işletim sistemi uyarı verebilir (yukarıda anlatıldı).
- Visual Studio 2022 desteklenmez (.NET 10 gerekir).
- ML.NET'in `ForecastBySsa` yöntemi Intel MKL kütüphanesine ihtiyaç duyar ve yalnızca Windows'ta ek kurulum olmadan çalışır.
  Apple Silicon (M serisi) Mac'lerde ve Linux'ta yerine eşdeğer bir C# uygulaması devreye girer; trend değerleri küçük
  farklılıklar gösterebilir.
- Uyarılardaki işlem günü hesabında hafta sonları atlanır, resmî tatiller dikkate alınmaz.
- Haber kaynakları yalnızca son haberleri verir; geçmiş haberler, veriler düzenli güncellendikçe birikir.
- GDELT kısa sürede çok istek alınca geçici olarak yanıt vermeyebilir (HTTP 429); bu durumda haberler yalnızca
  RSS kaynaklarından gelir.
- KAP ve TCMB EVDS kaynakları henüz eklenmedi.

## Ekip için çalışma kuralları

1. Çalışmaya başlamadan önce `git pull` yapın.
2. `main` dalına doğrudan gönderim yapılmaz; her iş kendi dalında yürür: `git checkout -b ad/is-adi`.
3. İş bitince pull request açılır; en az bir ekip arkadaşı inceleyip onaylar.
4. `BorsaTahmin.Core`'daki ortak arayüzleri değiştirmek ekip kararıdır.
5. Göndermeden önce `dotnet build` ve `dotnet test` çalıştırın.
6. Paket sürümleri yalnızca `Directory.Packages.props` dosyasında tutulur; projelere paket eklerken sürüm yazılmaz.
7. Ham veri, `borsa.db` ve API anahtarları depoya eklenmez (`.gitignore`).
