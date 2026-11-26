using BorsaTahmin.Core.Models;

namespace BorsaTahmin.Core.Abstractions;

/// <summary>Hibrit yön tahmin motoru (Aşama 2).</summary>
public interface IDirectionPredictor
{
    /// <summary>Model A (yalnızca fiyat) ve Model B (fiyat + duygu) modellerini eğitir, kaydeder ve metriklerini döndürür.</summary>
    IReadOnlyList<ModelMetrics> TrainAndSaveModel(string dataPath);

    /// <summary>
    /// <paramref name="date"/> işlem gününün özelliklerinden ertesi işlem gününün yönünü tahmin eder.
    /// Özellikleri veritabanından okuyacağı için async'tir.
    /// </summary>
    Task<DirectionResult> PredictNextDayAsync(string symbol, DateOnly date, string modelName = ModelNames.B, CancellationToken ct = default);
}
