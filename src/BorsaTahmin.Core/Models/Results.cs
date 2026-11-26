namespace BorsaTahmin.Core.Models;

/// <summary>Duygu modelinin bir başlık için sonucu.</summary>
public sealed record SentimentResult(Sentiment Label, float PPos, float PNeg, float PNeu);

/// <summary>Bir hisse için ertesi işlem günü yön tahmini.</summary>
public sealed record DirectionResult(string Symbol, DateOnly ForDate, string ModelName, Direction Direction, float Probability);

/// <summary>Bir modelin test metrikleri; model dosyasının yanında JSON olarak saklanır.</summary>
public sealed record ModelMetrics(string ModelName, DateTime TrainedAt, double Accuracy, double F1, double Auc);
