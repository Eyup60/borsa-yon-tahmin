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

/// <summary>Veri Kaynakları sayfası (UI-01, UI-08): veri çekme tetikleyicisi ve kaynak durumları.</summary>
public sealed partial class DataSourcesViewModel : ViewModelBase
{
    internal static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private readonly DataSyncService? _syncService;
    private readonly SqliteMarketDataRepository? _repository;
    private readonly ErrorHandler? _errors;
    private readonly AppOptions _options;
    private readonly ILogger<DataSourcesViewModel> _logger;

    public DataSourcesViewModel(
        IMessenger messenger,
        DataSyncService syncService,
        SqliteMarketDataRepository repository,
        ErrorHandler errors,
        IOptions<AppOptions> options,
        ILogger<DataSourcesViewModel> logger) : base(messenger)
    {
        _syncService = syncService;
        _repository = repository;
        _errors = errors;
        _options = options.Value;
        _logger = logger;

        DatabasePathText = _options.ResolveDatabasePath();
    }

    public ObservableCollection<DataSourceStatusItemViewModel> Sources { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SyncAllCommand))]
    private bool _isSyncing;

    [ObservableProperty]
    private string _statusMessage = "Henüz güncelleme yapılmadı. Verileri çekmek için \"Verileri Güncelle\" düğmesine basın.";

    [ObservableProperty]
    private string _lastSummaryText = "—";

    [ObservableProperty]
    private string _databasePathText = "";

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
            foreach (var name in new[] { "Yahoo Finance", "Finans RSS", "GDELT" })
            {
                var found = statuses.FirstOrDefault(s => string.Equals(s.Source, name, StringComparison.OrdinalIgnoreCase))
                            ?? new DataSourceStatus { Source = name };
                Sources.Add(new DataSourceStatusItemViewModel(found));
            }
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

        IsSyncing = true;
        StatusMessage = "Veriler güncelleniyor (fiyatlar, haberler ve duygu skorları)…";
        try
        {
            DataSyncReport? report = null;
            var ok = await _errors.RunAsync("Verileri güncelleme", async token =>
            {
                report = await _syncService.SyncAllAsync(token);
            }, ct);

            await LoadAsync(ct);

            if (ok && report is not null)
            {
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
                StatusMessage = "Güncelleme sırasında bağlantı hatası oluştu; kayıtlı verilerle devam ediliyor.";
            }
        }
        finally
        {
            IsSyncing = false;
        }
    }

    private bool CanSync() => !IsSyncing;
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
}
