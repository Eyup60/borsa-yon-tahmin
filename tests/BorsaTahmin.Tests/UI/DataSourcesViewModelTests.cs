using BorsaTahmin.App.Messages;
using BorsaTahmin.App.Services;
using BorsaTahmin.App.ViewModels;
using BorsaTahmin.Data.Services;
using CommunityToolkit.Mvvm.Messaging;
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
}
