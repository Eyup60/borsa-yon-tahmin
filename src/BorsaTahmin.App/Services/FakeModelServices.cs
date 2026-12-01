using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Models;

namespace BorsaTahmin.App.Services;

// Duygu ve yön modelleri (.zip) gelene kadar paneller bu sahte servislerle geliştirilir.
// Gerçek servisler AddBorsaML içinde kaydedilince bunlar kendiliğinden devreden çıkar (AppHost'ta TryAdd).

/// <summary>Sahte duygu servisi: her başlığa "Nötr" der.</summary>
public sealed class FakeSentimentService : ISentimentService
{
    public ModelMetrics TrainAndSaveModel(string dataPath) =>
        throw new NotSupportedException("Sahte duygu servisi model eğitmez.");

    public SentimentResult PredictSentiment(string headline) => new(Sentiment.Notr, PPos: 0f, PNeg: 0f, PNeu: 1f);
}

/// <summary>Sahte yön servisi: her hisse için %50 olasılıkla "Yükseliş" der; model adı "(sahte)" ile işaretlenir.</summary>
public sealed class FakeDirectionPredictor : IDirectionPredictor
{
    public IReadOnlyList<ModelMetrics> TrainAndSaveModel(string dataPath) =>
        throw new NotSupportedException("Sahte yön servisi model eğitmez.");

    public Task<DirectionResult> PredictNextDayAsync(
        string symbol, DateOnly date, string modelName = ModelNames.B, CancellationToken ct = default)
    {
        var next = date.AddDays(1);
        while (next.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            next = next.AddDays(1);
        }

        return Task.FromResult(new DirectionResult(symbol, next, $"{modelName} (sahte)", Direction.Yukselis, 0.5f));
    }
}
