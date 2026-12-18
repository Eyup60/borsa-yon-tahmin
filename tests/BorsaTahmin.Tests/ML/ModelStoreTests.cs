using BorsaTahmin.Core.Exceptions;
using BorsaTahmin.Core.Options;
using BorsaTahmin.ML.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.ML;

namespace BorsaTahmin.Tests.ML;

/// <summary>
/// Model yükleme (ALT-03). Ekibin gerçek modelleri henüz yok; test kendi küçük modelini eğitip kaydeder.
/// </summary>
public sealed class ModelStoreTests
{
    [Fact]
    public void ModelYoksa_ModelNotFoundExceptionFirlatilir()
    {
        var store = CreateStore(EmptyDirectory());

        Assert.False(store.HasModel(ModelStore.SentimentModel));
        var error = Assert.Throws<ModelNotFoundException>(() => store.Load(ModelStore.SentimentModel));
        Assert.EndsWith(ModelStore.SentimentModel, error.ModelPath);
    }

    /// <summary>Kaydedilen .zip yeni bir ModelStore ile yüklenir ve aynı anda gelen tahminlerde tutarlı sonuç verir.</summary>
    [Fact]
    public async Task KaydedilenModel_YuklenipEsZamanliTahminUretir()
    {
        var directory = EmptyDirectory();
        var trainer = CreateStore(directory);
        var ml = trainer.Context;

        // y = 2x örnek verisi
        var data = ml.Data.LoadFromEnumerable(Enumerable.Range(0, 50).Select(i => new Point { X = i, Label = 2 * i }));
        var pipeline = ml.Transforms.Concatenate("Features", nameof(Point.X))
            .Append(ml.Regression.Trainers.Sdca(maximumNumberOfIterations: 50));
        var model = pipeline.Fit(data);
        var expected = ml.Model.CreatePredictionEngine<Point, Score>(model).Predict(new Point { X = 10 }).Value;
        trainer.Save(model, data.Schema, "test_model.zip");

        // Yeni bir ModelStore: model diskteki .zip'ten yüklenir.
        var store = CreateStore(directory);
        Assert.True(store.HasModel("test_model.zip"));

        var results = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ =>
            Task.Run(() => store.Predict<Point, Score>("test_model.zip", new Point { X = 10 }).Value, TestContext.Current.CancellationToken)));

        Assert.All(results, r => Assert.Equal(expected, r));
    }

    [Fact]
    public void DisktekiModelGuncellenince_YenidenYuklenir()
    {
        var directory = EmptyDirectory();
        try
        {
            var trainer = CreateStore(directory);
            var reader = CreateStore(directory);
            var ml = trainer.Context;

            // İlk model: y = 2x
            var data1 = ml.Data.LoadFromEnumerable(Enumerable.Range(0, 50).Select(i => new Point { X = i, Label = 2 * i }));
            var model1 = ml.Transforms.Concatenate("Features", nameof(Point.X))
                .Append(ml.Regression.Trainers.Sdca(maximumNumberOfIterations: 100))
                .Fit(data1);
            var expected1 = ml.Model.CreatePredictionEngine<Point, Score>(model1).Predict(new Point { X = 10 }).Value;
            trainer.Save(model1, data1.Schema, "reload_model.zip");
            var path = reader.FindModelPath("reload_model.zip")!;
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-5));

            var firstPred = reader.Predict<Point, Score>("reload_model.zip", new Point { X = 10 }).Value;
            Assert.Equal(expected1, firstPred);

            // İkinci model: y = 2x + 100 (farklı yazım zamanı ile diske yazılır)
            var data2 = ml.Data.LoadFromEnumerable(Enumerable.Range(0, 50).Select(i => new Point { X = i, Label = (2 * i) + 100 }));
            var model2 = ml.Transforms.Concatenate("Features", nameof(Point.X))
                .Append(ml.Regression.Trainers.Sdca(maximumNumberOfIterations: 100))
                .Fit(data2);
            var expected2 = ml.Model.CreatePredictionEngine<Point, Score>(model2).Predict(new Point { X = 10 }).Value;
            Assert.NotEqual(expected1, expected2);

            trainer.Save(model2, data2.Schema, "reload_model.zip");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);

            var secondPred = reader.Predict<Point, Score>("reload_model.zip", new Point { X = 10 }).Value;
            Assert.Equal(expected2, secondPred);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static ModelStore CreateStore(string directory) => new(
        new MLContext(seed: 42),
        Options.Create(new AppOptions { UserDataDirectory = directory }),
        NullLogger<ModelStore>.Instance);

    private static string EmptyDirectory() => Path.Combine(Path.GetTempPath(), "borsa-models-" + Guid.NewGuid().ToString("N"));

    public sealed class Point
    {
        public float X { get; set; }

        public float Label { get; set; }
    }

    public sealed class Score
    {
        [Microsoft.ML.Data.ColumnName("Score")]
        public float Value { get; set; }
    }
}
