using System.Globalization;
using BorsaTahmin.App.Services;
using BorsaTahmin.App.ViewModels;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Exceptions;
using BorsaTahmin.Core.Models;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace BorsaTahmin.Tests.UI;

public sealed class NewsSentimentViewModelTests
{
    private static NewsSentimentViewModel Create(ISentimentService sentiment) =>
        new(TestServices.CreateRepository(), sentiment, new WeakReferenceMessenger(), NullLogger<NewsSentimentViewModel>.Instance);

    /// <summary>Kayıtlı etiketler kullanılır, etiketsiz başlık modele sorulur; metinler bilgisayarın dilinden bağımsız Türkçe biçimlenir.</summary>
    [Fact]
    public async Task Haberler_EtiketleriyleVeTurkceBicimdeListelenir()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            var sentiment = Substitute.For<ISentimentService>();
            sentiment.PredictSentiment(Arg.Any<string>()).Returns(new SentimentResult(Sentiment.Notr, 0.1f, 0.1f, 0.8f));
            var viewModel = Create(sentiment);

            await viewModel.LoadAsync("THYAO", TestContext.Current.CancellationToken);

            Assert.True(viewModel.HasNews);
            Assert.Equal(3, viewModel.NewsItems.Count);

            var positive = viewModel.NewsItems[0];
            Assert.True(positive.IsPositive);
            Assert.False(positive.IsNegative);
            Assert.Equal("Pozitif (%82)", positive.BadgeText);
            Assert.Equal($"Örnek · {DateTime.Today.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)} 10:00 (İşlem Günü: {DateTime.Today.ToString("dd.MM", CultureInfo.InvariantCulture)})", positive.MetaText);

            Assert.True(viewModel.NewsItems[1].IsNegative);
            Assert.Equal("Nötr (%80)", viewModel.NewsItems[2].BadgeText);
            sentiment.Received(1).PredictSentiment(Arg.Any<string>());

            Assert.Contains("S_d = +0,35", viewModel.DailyScoreSummary);
            Assert.Equal("THYAO için 3 haber listelendi.", viewModel.StatusMessage);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    /// <summary>Duygu modeli henüz eğitilmemişse etiketsiz başlıklar "Nötr" gösterilir, panel çökmez.</summary>
    [Fact]
    public async Task DuyguModeliYoksa_EtiketsizBaslikNotrOlur()
    {
        var sentiment = Substitute.For<ISentimentService>();
        sentiment.PredictSentiment(Arg.Any<string>()).Returns(_ => throw new ModelNotFoundException("sentiment_model.zip"));
        var viewModel = Create(sentiment);

        await viewModel.LoadAsync("THYAO", TestContext.Current.CancellationToken);

        var unlabeled = viewModel.NewsItems[2];
        Assert.Equal("Nötr", unlabeled.BadgeText);
        Assert.False(unlabeled.IsPositive);
        Assert.False(unlabeled.IsNegative);
    }

    /// <summary>Haberi olmayan hissede boş durum gösterilir.</summary>
    [Fact]
    public async Task HaberYoksa_BosDurumGosterilir()
    {
        var viewModel = Create(new FakeSentimentService());

        await viewModel.LoadAsync("ASELS", TestContext.Current.CancellationToken);

        Assert.False(viewModel.HasNews);
        Assert.Empty(viewModel.NewsItems);
        Assert.Equal("ASELS için kayıtlı haber başlığı bulunamadı.", viewModel.StatusMessage);
        Assert.Contains("veri yok", viewModel.DailyScoreSummary);
    }
}
