using System.Collections.Concurrent;
using System.Text.Json;
using BorsaTahmin.Core.Exceptions;
using BorsaTahmin.Core.Models;
using BorsaTahmin.Core.Options;
using BorsaTahmin.ML.Prediction;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.ML;

namespace BorsaTahmin.ML.Infrastructure;

/// <summary>
/// Eğitilmiş .zip modelleri yükler ve tahmin için güvenli erişim sağlar (ALT-03, Eyüp).
/// Modeller bir kez yüklenip önbellekte tutulur. <see cref="PredictionEngine{TSrc,TDst}"/> thread-safe olmadığı için
/// her (model, giriş, çıkış) türü için tek bir motor tutulur ve kullanım <c>lock</c> ile sıraya alınır.
/// </summary>
public sealed class ModelStore(MLContext ml, IOptions<AppOptions> options, ILogger<ModelStore> logger)
{
    public const string SentimentModel = "sentiment_model.zip";
    public const string DirectionModelB = "direction_model.zip";
    public const string DirectionModelA = "direction_model_a.zip";
    public const string SentimentMetrics = "sentiment_metrics.json";
    public const string DirectionMetrics = "direction_metrics.json";

    /// <summary>Duygu modelinin ayrıntılı değerlendirmesi: sınıf bazında P/R/F1 ve karışıklık matrisi (NLP-06).</summary>
    public const string SentimentEvaluation = "sentiment_evaluation.json";
    public const string DirectionComparison = "direction_comparison.json";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly ConcurrentDictionary<string, CachedModel> _models = new();
    private readonly Dictionary<(string File, Type In, Type Out), object> _engines = new();
    private readonly Lock _engineLock = new();

    private sealed record CachedModel(string Path, DateTime LastWriteUtc, ITransformer Model);

    public MLContext Context => ml;

    /// <summary>Modellerin kaydedildiği klasör (kullanıcı veri klasörü altında).</summary>
    public string ModelsDirectory => options.Value.ResolveModelsDirectory();

    /// <summary>Önce kullanıcı veri klasörüne, sonra uygulamanın yanındaki (pakete gömülü) models/ klasörüne bakar.</summary>
    public string? FindModelPath(string fileName)
    {
        foreach (var directory in new[] { ModelsDirectory, Path.Combine(AppContext.BaseDirectory, "models") })
        {
            var path = Path.Combine(directory, fileName);
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    public bool HasModel(string fileName) => FindModelPath(fileName) is not null;

    /// <summary>Modeli yükler; diskteki dosya güncellendiyse yeniden yükler, bulunamazsa <see cref="ModelNotFoundException"/> fırlatır.</summary>
    public ITransformer Load(string fileName)
    {
        var path = FindModelPath(fileName) ?? throw new ModelNotFoundException(Path.Combine(ModelsDirectory, fileName));
        var lastWriteUtc = File.GetLastWriteTimeUtc(path);

        if (_models.TryGetValue(fileName, out var cached)
            && string.Equals(cached.Path, path, StringComparison.Ordinal)
            && cached.LastWriteUtc == lastWriteUtc)
        {
            return cached.Model;
        }

        lock (_engineLock)
        {
            if (_models.TryGetValue(fileName, out cached)
                && string.Equals(cached.Path, path, StringComparison.Ordinal)
                && cached.LastWriteUtc == lastWriteUtc)
            {
                return cached.Model;
            }

            var loaded = ml.Model.Load(path, out _);
            _models[fileName] = new CachedModel(path, lastWriteUtc, loaded);
            InvalidateEnginesLocked(fileName);
            logger.LogInformation("Model yüklendi: {Path}", path);
            return loaded;
        }
    }

    /// <summary>Thread-safe tahmin.</summary>
    public TOut Predict<TIn, TOut>(string fileName, TIn input)
        where TIn : class
        where TOut : class, new()
    {
        var model = Load(fileName);
        lock (_engineLock)
        {
            var key = (fileName, typeof(TIn), typeof(TOut));
            if (!_engines.TryGetValue(key, out var engine))
            {
                engine = ml.Model.CreatePredictionEngine<TIn, TOut>(model);
                _engines[key] = engine;
            }

            return ((PredictionEngine<TIn, TOut>)engine).Predict(input);
        }
    }

    /// <summary>Modeli kaydeder ve önbelleği yeniler (Trainer kullanır).</summary>
    public void Save(ITransformer model, DataViewSchema inputSchema, string fileName)
    {
        Directory.CreateDirectory(ModelsDirectory);
        var path = Path.Combine(ModelsDirectory, fileName);
        ml.Model.Save(model, inputSchema, path);
        var lastWriteUtc = File.GetLastWriteTimeUtc(path);
        lock (_engineLock)
        {
            _models[fileName] = new CachedModel(path, lastWriteUtc, model);
            InvalidateEnginesLocked(fileName);
        }

        logger.LogInformation("Model kaydedildi: {Path}", path);
    }

    private void InvalidateEnginesLocked(string fileName)
    {
        foreach (var key in _engines.Keys.Where(k => k.File == fileName).ToList())
        {
            _engines.Remove(key);
        }
    }

    public IReadOnlyList<ModelMetrics> ReadMetrics(string fileName)
    {
        var path = FindModelPath(fileName);
        if (path is null)
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<ModelMetrics>>(File.ReadAllText(path), JsonOptions) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            logger.LogWarning(ex, "Metrik dosyası okunamadı: {Path}", path);
            return [];
        }
    }

    /// <summary>Model klasörüne girintili JSON yazar (metrik dışındaki ayrıntılı değerlendirme dosyaları için).</summary>
    public void WriteJson<T>(string fileName, T value)
    {
        Directory.CreateDirectory(ModelsDirectory);
        File.WriteAllText(Path.Combine(ModelsDirectory, fileName), JsonSerializer.Serialize(value, JsonOptions));
    }

    public void WriteMetrics(string fileName, IEnumerable<ModelMetrics> metrics)
    {
        Directory.CreateDirectory(ModelsDirectory);
        File.WriteAllText(Path.Combine(ModelsDirectory, fileName), JsonSerializer.Serialize(metrics.ToList(), JsonOptions));
    }

    public EgitimKarsilastirmaSonucu? ReadComparisonReport()
    {
        var path = FindModelPath(DirectionComparison);
        if (path is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<EgitimKarsilastirmaSonucu>(File.ReadAllText(path), JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            logger.LogWarning(ex, "Karşılaştırma raporu okunamadı: {Path}", path);
            return null;
        }
    }

    public void WriteComparisonReport(EgitimKarsilastirmaSonucu report)
    {
        Directory.CreateDirectory(ModelsDirectory);
        File.WriteAllText(
            Path.Combine(ModelsDirectory, DirectionComparison),
            JsonSerializer.Serialize(report, JsonOptions));
    }
}
