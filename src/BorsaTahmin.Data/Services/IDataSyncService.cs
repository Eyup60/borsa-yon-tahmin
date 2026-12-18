namespace BorsaTahmin.Data.Services;

/// <summary>Veri senkronizasyonu sırasında arayüze bildirilen adım ve yüzde bilgisi (VR-09).</summary>
public sealed record SyncProgress(string Step, int Percent);

public sealed record DataSyncReport(
    int NewPriceBars,
    int NewNewsItems,
    int UpdatedSentimentDays,
    IReadOnlyList<string> Warnings);

public interface IDataSyncService
{
    Task<DataSyncReport> SyncAsync(IProgress<SyncProgress>? progress = null, CancellationToken ct = default);
}
