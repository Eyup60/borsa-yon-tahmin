using System.Collections.ObjectModel;
using System.Globalization;
using BorsaTahmin.App.Messages;
using BorsaTahmin.App.Services;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Data.Persistence;
using BorsaTahmin.Data.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.App.ViewModels;

/// <summary>Veri Kaynakları sayfası ve üst çubuk güncelleme durumu (UI-01, UI-08).</summary>
public sealed partial class DataSourcesViewModel : ViewModelBase
{
    internal static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly string[] DefaultSourceNames = ["Yahoo Finance", "Finans RSS", "KAP", "GDELT"];

    private readonly IDataSyncService? _syncService;
    private readonly INewsArchiveImporter? _archiveImporter;
    private readonly SqliteMarketDataRepository? _repository;
    private readonly ErrorHandler? _errors;
    private readonly AppOptions _options;
    private readonly ILogger<DataSourcesViewModel> _logger;
    private CancellationTokenSource? _syncCts;

    public DataSourcesViewModel(
        IMessenger messenger,
        IDataSyncService? syncService,
        INewsArchiveImporter? archiveImporter,
        SqliteMarketDataRepository? repository,
        ErrorHandler errors,
        IOptions<AppOptions> options,
        ILogger<DataSourcesViewModel> logger) : base(messenger)
    {
        _syncService = syncService;
        _archiveImporter = archiveImporter;
        _repository = repository;
        _errors = errors;
        _options = options.Value;
        _logger = logger;

        DatabasePathText = _options.ResolveDatabasePath();
    }

    public ObservableCollection<DataSourceStatusItemViewModel> Sources { get; } = [];

    /// <summary>Görünüm tarafından bağlanan dosya seçici (CSV / JSON haber arşivi için).</summary>
    public Func<Task<string?>>? PickArchiveFileAsync { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SyncAllCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelSyncCommand))]
    [NotifyCanExecuteChangedFor(nameof(ImportArchiveCommand))]
    private bool _isSyncing;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SyncAllCommand))]
    [NotifyCanExecuteChangedFor(nameof(ImportArchiveCommand))]
    private bool _isImporting;

    [ObservableProperty]
    private string _progressStep = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressPercentText))]
    private int _progressPercent;

    public string ProgressPercentText => $"%{ProgressPercent}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastUpdatedText))]
    private DateTime? _lastUpdatedAt;

    public string LastUpdatedText => LastUpdatedAt is { } dt
        ? dt.Date == DateTime.Today
            ? $"Son güncelleme: {dt.ToString("HH:mm", Turkish)}"
            : $"Son güncelleme: {dt.ToString("dd.MM HH:mm", Turkish)}"
        : "Son güncelleme: —";

    [ObservableProperty]
    private string _statusMessage = "Henüz güncelleme yapılmadı. Verileri çekmek için \"Verileri Güncelle\" düğmesine basın.";

    [ObservableProperty]
    private string _lastSummaryText = "—";

    [ObservableProperty]
    private string _databasePathText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDatabaseTotals))]
    private string _databaseTotalsText = "";

    public bool HasDatabaseTotals => !string.IsNullOrWhiteSpace(DatabaseTotalsText);

    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (_repository is null)
        {
            return;
        }

        try
        {
            await _repository.EnsureInitializedAsync(ct);
            var statuses = await _repository.GetSourceStatusesAsync(ct);

            Sources.Clear();
            foreach (var name in DefaultSourceNames)
            {
                var found = statuses.FirstOrDefault(s => string.Equals(s.Source, name, StringComparison.OrdinalIgnoreCase))
                            ?? new DataSourceStatus { Source = name };
                Sources.Add(new DataSourceStatusItemViewModel(found));
            }

            foreach (var extra in statuses.Where(s =>
                         !DefaultSourceNames.Any(d => string.Equals(d, s.Source, StringComparison.OrdinalIgnoreCase))))
            {
                Sources.Add(new DataSourceStatusItemViewModel(extra));
            }

            var latestSuccess = statuses
                .Where(s => s.LastSuccessAt.HasValue)
                .Select(s => s.LastSuccessAt!.Value)
                .DefaultIfEmpty()
                .Max();

            if (latestSuccess != default && (LastUpdatedAt is null || latestSuccess > LastUpdatedAt.Value))
            {
                LastUpdatedAt = latestSuccess;
            }

            var (priceCount, newsCount) = await _repository.GetTotalRecordCountsAsync(ct);
            DatabaseTotalsText = $"{priceCount.ToString("N0", Turkish)} fiyat çubuğu · {newsCount.ToString("N0", Turkish)} haber";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Veri kaynakları durumu yüklenemedi");
        }
    }

    [RelayCommand(CanExecute = nameof(CanSync))]
    private async Task SyncAllAsync(CancellationToken ct = default)
    {
        if (_syncService is null || _errors is null)
        {
            return;
        }

        _syncCts?.Dispose();
        _syncCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = _syncCts.Token;

        IsSyncing = true;
        ProgressPercent = 0;
        ProgressStep = "Güncelleme başlatılıyor…";
        StatusMessage = "Veriler güncelleniyor (fiyatlar, haberler ve duygu skorları)…";

        var uiContext = SynchronizationContext.Current;
        var progress = new SyncProgressReporter(update => ReportProgress(update, uiContext));

        try
        {
            DataSyncReport? report = null;
            var ok = await _errors.RunAsync("Verileri güncelleme", async innerToken =>
            {
                report = await _syncService.SyncAsync(progress, innerToken);
            }, token);

            if (token.IsCancellationRequested)
            {
                ProgressStep = "İptal edildi.";
                StatusMessage = "Veri güncelleme kullanıcı tarafından iptal edildi.";
                await LoadAsync(CancellationToken.None);
                return;
            }

            await LoadAsync(CancellationToken.None);

            if (ok && report is not null)
            {
                ProgressPercent = 100;
                ProgressStep = "Tamamlandı.";
                LastUpdatedAt = DateTime.Now;
                LastSummaryText = string.Format(
                    Turkish,
                    "+{0} yeni fiyat çubuğu, +{1} yeni haber başlığı, {2} gün duygu skoru güncellendi.",
                    report.NewPriceBars, report.NewNewsItems, report.UpdatedSentimentDays);

                StatusMessage = report.Warnings.Count == 0
                    ? "Tüm veri kaynakları başarıyla güncellendi."
                    : $"Güncelleme tamamlandı ({report.Warnings.Count} uyarı: {report.Warnings[0]}).";

                Messenger.Send(new DataRefreshedMessage());
            }
            else
            {
                StatusMessage = _errors.IsOffline
                    ? "Güncelleme sırasında bağlantı hatası oluştu; kayıtlı verilerle devam ediliyor."
                    : "Güncelleme sırasında hata oluştu; kayıtlı verilerle devam ediliyor.";
            }
        }
        finally
        {
            IsSyncing = false;
            _syncCts?.Dispose();
            _syncCts = null;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void CancelSync()
    {
        if (_syncCts is { IsCancellationRequested: false })
        {
            ProgressStep = "İptal ediliyor…";
            StatusMessage = "Veri güncelleme iptal ediliyor…";
            _syncCts.Cancel();
        }
    }

    [RelayCommand(CanExecute = nameof(CanImport))]
    private async Task ImportArchiveAsync(CancellationToken ct = default)
    {
        if (_archiveImporter is null || _errors is null || PickArchiveFileAsync is null)
        {
            return;
        }

        var filePath = await PickArchiveFileAsync();
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        await ImportArchiveFromPathAsync(filePath, ct);
    }

    public async Task ImportArchiveFromPathAsync(string filePath, CancellationToken ct = default)
    {
        if (_archiveImporter is null || _errors is null)
        {
            return;
        }

        IsImporting = true;
        StatusMessage = $"Arşiv dosyası içe aktarılıyor ({Path.GetFileName(filePath)})…";
        try
        {
            ArchiveImportResult? result = null;
            var ok = await _errors.RunAsync("Arşiv içe aktarma", async token =>
            {
                result = await _archiveImporter.ImportAsync(filePath, token);
                if (_repository is not null)
                {
                    await _repository.UpsertSourceStatusAsync(new DataSourceStatus
                    {
                        Source = "Arşiv",
                        LastSuccessAt = DateTime.Now,
                        LastError = result.ErrorCount > 0 ? $"{result.ErrorCount} hatalı satır atlandı" : null,
                        RecordCount = result.InsertedCount
                    }, token);
                }
            }, ct);

            await LoadAsync(CancellationToken.None);

            if (ok && result is not null)
            {
                LastUpdatedAt = DateTime.Now;
                LastSummaryText = result.UpdatedSentimentDays > 0
                    ? string.Format(
                        Turkish,
                        "Arşiv: +{0} yeni haber aktarıldı, {1} tekrar atlandı, {2} hatalı satır, {3} gün duygu skoru güncellendi.",
                        result.InsertedCount, result.SkippedDuplicateCount, result.ErrorCount, result.UpdatedSentimentDays)
                    : string.Format(
                        Turkish,
                        "Arşiv: +{0} yeni haber aktarıldı, {1} tekrar atlandı, {2} hatalı satır.",
                        result.InsertedCount, result.SkippedDuplicateCount, result.ErrorCount);
                StatusMessage = result.ErrorCount == 0
                    ? "Haber arşivi başarıyla içe aktarıldı."
                    : $"Haber arşivi içe aktarıldı ({result.ErrorCount} hatalı satır atlandı).";

                if (result.InsertedCount > 0)
                {
                    Messenger.Send(new DataRefreshedMessage());
                }
            }
            else
            {
                StatusMessage = "Arşiv dosyası içe aktarılırken hata oluştu.";
            }
        }
        finally
        {
            IsImporting = false;
        }
    }

    private void ReportProgress(SyncProgress update, SynchronizationContext? uiContext)
    {
        void Apply()
        {
            ProgressStep = update.Step;
            ProgressPercent = Math.Clamp(update.Percent, 0, 100);
            StatusMessage = $"{update.Step} (%{ProgressPercent})";
        }

        if (uiContext is not null && SynchronizationContext.Current != uiContext)
        {
            uiContext.Post(_ => Apply(), null);
        }
        else
        {
            Apply();
        }
    }

    private bool CanSync() => !IsSyncing && !IsImporting;

    private bool CanCancel() => IsSyncing;

    private bool CanImport() => !IsSyncing && !IsImporting;

    private sealed class SyncProgressReporter(Action<SyncProgress> onReport) : IProgress<SyncProgress>
    {
        public void Report(SyncProgress value) => onReport(value);
    }
}

public sealed class DataSourceStatusItemViewModel(DataSourceStatus status)
{
    public string Source { get; } = status.Source;

    public string LastSuccessText => status.LastSuccessAt is { } dt
        ? dt.ToString("dd.MM.yyyy HH:mm", DataSourcesViewModel.Turkish)
        : "Henüz çekilmedi";

    public string RecordCountText => status.RecordCount > 0
        ? string.Format(DataSourcesViewModel.Turkish, "{0:N0} kayıt", status.RecordCount)
        : "—";

    public string StateText => !string.IsNullOrWhiteSpace(status.LastError)
        ? $"Hata: {status.LastError}"
        : status.LastSuccessAt is not null
            ? "Hazır"
            : "Bekliyor";

    public bool HasError => !string.IsNullOrWhiteSpace(status.LastError);

    public bool IsReady => !HasError && status.LastSuccessAt is not null;
}
