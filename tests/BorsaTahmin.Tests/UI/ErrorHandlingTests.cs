using System.Globalization;
using BorsaTahmin.App.Services;
using BorsaTahmin.Core.Exceptions;
using BorsaTahmin.Core.Models;
using BorsaTahmin.ML.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.ML;

namespace BorsaTahmin.Tests.UI;

/// <summary>Merkezi hata yönetimi (ALT-04): bağlantı kesintisi, model yokluğu ve beklenmeyen hatalar.</summary>
public sealed class ErrorHandlingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Veri kaynağına ulaşılamaz: uygulama çökmez, uyarı çıkar, grafik kayıtlı verilerle dolu kalır.</summary>
    [Fact]
    public async Task BaglantiKesilince_KayitliVerilerleDevamEdilir()
    {
        var viewModel = TestServices.CreateMainWindowViewModel(
            TestServices.CreateRepository(), TestServices.CreateOptions(), TestServices.CreateNetwork());
        await viewModel.InitializeAsync();
        await viewModel.Chart.LoadAsync("THYAO", Ct);
        Assert.Equal("Çevrimiçi", viewModel.StatusText.Split(" · ")[0]);

        var ok = await viewModel.Errors.RunAsync(
            "Verileri güncelleme", _ => throw new DataSourceException("Yahoo Finance", "Zaman aşımı"), Ct);

        Assert.False(ok);
        Assert.True(viewModel.Errors.IsOffline);
        Assert.Equal("Verileri güncelleme: Yahoo Finance kaynağına ulaşılamadı. Kayıtlı verilerle devam ediliyor.", viewModel.Errors.Message);
        Assert.True(viewModel.Chart.HasData);
        Assert.StartsWith("Çevrimdışı — kayıtlı veriler gösteriliyor (son veri: ", viewModel.OfflineWarning);
        Assert.StartsWith("Çevrimdışı · ", viewModel.StatusText);

        // Bağlantı gelince bir sonraki başarılı işlemde uyarı kalkar.
        viewModel.Errors.DismissCommand.Execute(null);
        var retried = await viewModel.Errors.RunAsync("Verileri güncelleme", _ => Task.CompletedTask, Ct);

        Assert.True(retried);
        Assert.False(viewModel.Errors.IsOffline);
        Assert.Null(viewModel.Errors.Message);
        Assert.Null(viewModel.OfflineWarning);
    }

    /// <summary>İnternet yokken açılış (UC-7): çevrimdışı uyarısı görünür, hisse değiştirmek hatasız çalışır.</summary>
    [Fact]
    public async Task AgYokkenAcilinca_CevrimdisiUyarisiGorunurVeHisseDegisir()
    {
        var viewModel = TestServices.CreateMainWindowViewModel(
            TestServices.CreateRepository(), TestServices.CreateOptions(), TestServices.CreateNetwork(available: false));

        await viewModel.InitializeAsync();
        viewModel.StockList.SelectedStock = viewModel.StockList.Stocks.Single(s => s.Symbol == "ASELS");
        await viewModel.Chart.LoadAsync("ASELS", Ct);

        Assert.True(viewModel.Errors.IsOffline);
        Assert.NotNull(viewModel.OfflineWarning);
        Assert.False(viewModel.Errors.HasMessage);
        Assert.True(viewModel.Chart.HasData);
        Assert.Equal("ASELS", viewModel.Chart.Bars[0].Symbol);
    }

    /// <summary>Model dosyası yok: uygulama açılır, alt çubuk "yok" der, tahmin denemesi Trainer'ı önerir (ALT-03).</summary>
    [Fact]
    public async Task ModelYokken_UygulamaAcilirVeTrainerOnerilir()
    {
        var viewModel = TestServices.CreateMainWindowViewModel(new EmptyMarketDataRepository(), TestServices.CreateOptions());
        await viewModel.InitializeAsync();

        var ok = await viewModel.Errors.RunAsync(
            "Tahmin", _ => throw new ModelNotFoundException("models/direction_model.zip"), Ct);

        Assert.False(ok);
        Assert.Contains("Duygu modeli: yok · Yön modeli: yok", viewModel.StatusText);
        Assert.Equal("Tahmin: model bulunamadı — Trainer'ı çalıştırın.", viewModel.Errors.Message);
        Assert.False(viewModel.Errors.IsOffline);
    }

    /// <summary>Model eğitilmişse alt çubuk, Trainer'ın metrik dosyasındaki eğitim tarihini sürüm olarak gösterir (UI-09).</summary>
    [Fact]
    public async Task ModelVarsa_AltCubukEgitimTarihiniGosterir()
    {
        var options = TestServices.CreateOptions();
        var store = new ModelStore(new MLContext(seed: 42), Options.Create(options), NullLogger<ModelStore>.Instance);
        Directory.CreateDirectory(store.ModelsDirectory);
        await File.WriteAllTextAsync(Path.Combine(store.ModelsDirectory, ModelStore.DirectionModelB), "", Ct);
        var trainedAt = new DateTime(2026, 12, 12, 11, 30, 0, DateTimeKind.Utc);
        store.WriteMetrics(ModelStore.DirectionMetrics, [new ModelMetrics(ModelNames.B, trainedAt, 0.55, 0.5, 0.6)]);

        var viewModel = TestServices.CreateMainWindowViewModel(new EmptyMarketDataRepository(), options);
        await viewModel.InitializeAsync();

        var expected = trainedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.GetCultureInfo("tr-TR"));
        Assert.Contains($"Duygu modeli: yok · Yön modeli: {expected} sürümü", viewModel.StatusText);
    }

    [Theory]
    [InlineData("http", "Güncelleme: internet bağlantısı kurulamadı. Kayıtlı verilerle devam ediliyor.", true)]
    [InlineData("timeout", "Güncelleme: internet bağlantısı kurulamadı. Kayıtlı verilerle devam ediliyor.", true)]
    [InlineData("other", "Güncelleme: beklenmeyen bir hata oluştu. Ayrıntılar günlükte.", false)]
    public async Task HataTuruneGoreTurkceMesajGosterilir(string kind, string expected, bool offline)
    {
        var errors = new ErrorHandler(TestServices.CreateNetwork(), NullLogger<ErrorHandler>.Instance);
        Exception error = kind switch
        {
            "http" => new HttpRequestException("Ağa ulaşılamıyor"),
            "timeout" => new TaskCanceledException("İstek zaman aşımına uğradı", new TimeoutException()),
            _ => new InvalidOperationException("Beklenmeyen durum"),
        };

        var ok = await errors.RunAsync("Güncelleme", _ => throw error, Ct);

        Assert.False(ok);
        Assert.Equal(expected, errors.Message);
        Assert.Equal(offline, errors.IsOffline);
    }

    /// <summary>Kullanıcı iptal ederse hata sayılmaz, şerit açılmaz.</summary>
    [Fact]
    public async Task KullaniciIptalEdince_HataGosterilmez()
    {
        var errors = new ErrorHandler(TestServices.CreateNetwork(), NullLogger<ErrorHandler>.Instance);
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        var ok = await errors.RunAsync("Güncelleme", token => Task.Delay(1000, token), cancel.Token);

        Assert.False(ok);
        Assert.False(errors.HasMessage);
    }
}
