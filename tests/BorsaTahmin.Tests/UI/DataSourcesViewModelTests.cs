using BorsaTahmin.App.Messages;
using BorsaTahmin.App.Services;
using BorsaTahmin.App.ViewModels;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Data.Persistence;
using BorsaTahmin.Data.Services;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace BorsaTahmin.Tests.UI;

public sealed class DataSourcesViewModelTests
{
    [Fact]
    public async Task SyncAll_IlerlemeBildirirVeSonGuncellemeSaatiniGunceller()
    {
        var messenger = new WeakReferenceMessenger();
        var refreshed = false;
        messenger.Register<DataRefreshedMessage>(this, (_, _) => refreshed = true);

        var syncService = Substitute.For<IDataSyncService>();
        var stepsSeen = new List<(string Step, int Percent)>();

        syncService.SyncAsync(Arg.Any<IProgress<SyncProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var progress = ci.ArgAt<IProgress<SyncProgress>?>(0);
                progress?.Report(new SyncProgress("THYAO fiyatları çekiliyor…", 35));
                progress?.Report(new SyncProgress("KAP haberleri çekiliyor…", 70));
                return Task.FromResult(new DataSyncReport(12, 8, 3, []));
            });

        var errors = new ErrorHandler(TestServices.CreateNetwork(), NullLogger<ErrorHandler>.Instance);
        var vm = new DataSourcesViewModel(
            messenger,
            syncService,
            archiveImporter: null,
            repository: null,
            errors,
            Options.Create(TestServices.CreateOptions()),
            NullLogger<DataSourcesViewModel>.Instance);

        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DataSourcesViewModel.ProgressPercent))
            {
                stepsSeen.Add((vm.ProgressStep, vm.ProgressPercent));
            }
        };

        await vm.SyncAllCommand.ExecuteAsync(null);

        Assert.Contains(stepsSeen, x => x.Step == "THYAO fiyatları çekiliyor…" && x.Percent == 35);
        Assert.Contains(stepsSeen, x => x.Step == "KAP haberleri çekiliyor…" && x.Percent == 70);
        Assert.Equal(100, vm.ProgressPercent);
        Assert.Equal("%100", vm.ProgressPercentText);
        Assert.NotNull(vm.LastUpdatedAt);
        Assert.StartsWith("Son güncelleme:", vm.LastUpdatedText);
        Assert.False(vm.IsSyncing);
        Assert.True(refreshed);
    }

    [Fact]
    public async Task CancelSync_AktifSenkronizasyonuIptalEder()
    {
        var messenger = new WeakReferenceMessenger();
        var started = new TaskCompletionSource();
        var syncService = Substitute.For<IDataSyncService>();

        syncService.SyncAsync(Arg.Any<IProgress<SyncProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(async ci =>
            {
                var ct = ci.ArgAt<CancellationToken>(1);
                started.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
                return new DataSyncReport(0, 0, 0, []);
            });

        var errors = new ErrorHandler(TestServices.CreateNetwork(), NullLogger<ErrorHandler>.Instance);
        var vm = new DataSourcesViewModel(
            messenger,
            syncService,
            archiveImporter: null,
            repository: null,
            errors,
            Options.Create(TestServices.CreateOptions()),
            NullLogger<DataSourcesViewModel>.Instance);

        var syncTask = vm.SyncAllCommand.ExecuteAsync(null);
        await started.Task;

        Assert.True(vm.IsSyncing);
        Assert.True(vm.CancelSyncCommand.CanExecute(null));

        vm.CancelSyncCommand.Execute(null);
        await syncTask;

        Assert.False(vm.IsSyncing);
        Assert.False(errors.HasMessage);
        Assert.Contains("iptal", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ImportArchive_DosyaSecipIceAktarirVeOzetGosterir()
    {
        var messenger = new WeakReferenceMessenger();
        var refreshed = false;
        messenger.Register<DataRefreshedMessage>(this, (_, _) => refreshed = true);

        var importer = Substitute.For<INewsArchiveImporter>();
        importer.ImportAsync("/tmp/ornek-arsiv.csv", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ArchiveImportResult(15, 2, 1)));

        var errors = new ErrorHandler(TestServices.CreateNetwork(), NullLogger<ErrorHandler>.Instance);
        var vm = new DataSourcesViewModel(
            messenger,
            syncService: null,
            importer,
            repository: null,
            errors,
            Options.Create(TestServices.CreateOptions()),
            NullLogger<DataSourcesViewModel>.Instance)
        {
            PickArchiveFileAsync = () => Task.FromResult<string?>("/tmp/ornek-arsiv.csv")
        };

        await vm.ImportArchiveCommand.ExecuteAsync(null);

        Assert.Contains("+15", vm.LastSummaryText);
        Assert.Contains("2 tekrar", vm.LastSummaryText);
        Assert.Contains("1 hatalı", vm.LastSummaryText);
        Assert.True(refreshed);
        Assert.False(errors.HasMessage);
    }

    [Fact]
    public async Task LoadAsync_VeritabanindakiToplamFiyatVeHaberSayisiniGosterir()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        var appOptions = Options.Create(TestServices.CreateOptions());
        var repository = new SqliteMarketDataRepository(new TestDbFactory(dbOptions), appOptions);
        await repository.EnsureInitializedAsync(ct);

        await repository.UpsertPricesAsync([
            new PriceBar { Symbol = "THYAO", Date = new DateOnly(2026, 12, 16), Open = 300, High = 305, Low = 298, Close = 304, AdjClose = 304, Volume = 1000 },
            new PriceBar { Symbol = "THYAO", Date = new DateOnly(2026, 12, 17), Open = 304, High = 308, Low = 301, Close = 306, AdjClose = 306, Volume = 1200 },
        ], ct);
        await repository.InsertNewNewsAsync([
            new NewsItem { Symbol = "THYAO", PublishedAt = new DateTime(2026, 12, 17, 10, 0, 0), TradingDay = new DateOnly(2026, 12, 17), Headline = "THYAO yeni sefer duyurdu", Source = "Test", Url = "https://example.test/1" }
        ], ct);

        var errors = new ErrorHandler(TestServices.CreateNetwork(), NullLogger<ErrorHandler>.Instance);
        var vm = new DataSourcesViewModel(
            new WeakReferenceMessenger(),
            syncService: null,
            archiveImporter: null,
            repository,
            errors,
            appOptions,
            NullLogger<DataSourcesViewModel>.Instance);

        await vm.LoadAsync(ct);

        Assert.True(vm.HasDatabaseTotals);
        Assert.Equal("2 fiyat çubuğu · 1 haber", vm.DatabaseTotalsText);
    }

    private sealed class TestDbFactory(DbContextOptions<BorsaDbContext> options) : IDbContextFactory<BorsaDbContext>
    {
        public BorsaDbContext CreateDbContext() => new(options);
    }
}
