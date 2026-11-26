# Borsa Yön Tahmin Sistemi

**Finansal Haber Duygu Analizi ve Zaman Serisi ile Borsa Yön Tahmin Sistemi** — İleri Programlama dersi, Grup 11.

BIST'te işlem gören seçili hisseler ve BIST 100 için ertesi işlem gününün yönünü (Yükseliş / Düşüş) tahmin eden C# masaüstü uygulaması (.NET 10, ML.NET, Avalonia UI).

> ⚠ Akademik bir çalışmadır; tahminler yatırım tavsiyesi değildir.

## Proje yapısı

```
src/
  BorsaTahmin.Core      Ortak veri modelleri ve arayüzler
  BorsaTahmin.Data      Veri toplama, SQLite, zaman hizalama
  BorsaTahmin.ML        Duygu ve yön modelleri, model deposu
  BorsaTahmin.Trainer   Model eğitim aracı
  BorsaTahmin.App       Avalonia masaüstü arayüzü (MVVM)
tests/
  BorsaTahmin.Tests     xUnit v3 testleri
scripts/                Paketleme betikleri
```

Paket sürümleri tek yerde tutulur: `Directory.Packages.props`. Bir projeye paket eklerken sürüm yazılmaz.

## Kurulum

Gerekenler: **.NET 10 SDK**.

| İşletim sistemi | IDE | Eklenti |
|---|---|---|
| macOS | JetBrains Rider | AvaloniaRider |
| Windows | Visual Studio 2026 (VS 2022 .NET 10'u hedefleyemez) | Avalonia for Visual Studio |

```bash
git clone https://github.com/Eyup60/borsa-yon-tahmin.git
cd borsa-yon-tahmin
dotnet build
dotnet test
```

## Çalıştırma

```bash
dotnet run --project src/BorsaTahmin.App
```

Uygulama verileri kullanıcı veri klasöründe tutulur:
- macOS: `~/Library/Application Support/BorsaTahmin/`
- Windows: `%LOCALAPPDATA%\BorsaTahmin\`

Günlükler bu klasördeki `logs/borsatahmin-yyyyMMdd.log` dosyalarına yazılır; 14 günden eskileri otomatik silinir. Başka bir klasör kullanmak için: `Borsa__UserDataDirectory=/yol/klasör`.

## Paketleme

```bash
./scripts/publish.sh                  # macOS/Linux: osx-arm64 (.app) ve win-x64 (.zip)
```

```powershell
./scripts/publish.ps1                 # Windows: win-x64 (.zip)
```

Çıktılar `artifacts/` altına yazılır (git'e girmez). Paketler imzasızdır: macOS'ta ilk açılışta sağ tık → **Aç**, Windows'ta SmartScreen'de **Ek bilgi → Yine de çalıştır**.

## Ekip kuralları

1. Çalışmaya başlamadan önce `git pull`.
2. `main` dalına doğrudan push yok. Her iş kendi dalında: `git checkout -b ad/is-adi`.
3. Bitince pull request açın; en az bir arkadaş inceleyip onaylasın.
4. Core arayüzlerini değiştirmek ekip kararıdır.
5. Push'tan önce `dotnet build` ve `dotnet test` çalıştırın; GitHub Actions da her push'ta Linux ve Windows'ta derleyip test eder.
6. Ham veri, `borsa.db` ve API anahtarları repoya girmez (`.gitignore`).
