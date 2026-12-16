using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Models;
using BorsaTahmin.Core.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Data.Persistence;

public sealed class SqliteMarketDataRepository(
    IDbContextFactory<BorsaDbContext> dbFactory,
    IOptions<AppOptions> options) : IMarketDataRepository
{
    public async Task EnsureInitializedAsync(CancellationToken ct = default)
    {
        var dbPath = options.Value.ResolveDatabasePath();
        var dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.Database.EnsureCreatedAsync(ct);

        foreach (var stockOpt in options.Value.Stocks)
        {
            var existing = await db.Stocks.FindAsync([stockOpt.Symbol], ct);
            var aliases = string.Join(';', stockOpt.Aliases);
            if (existing is null)
            {
                db.Stocks.Add(new Stock
                {
                    Symbol = stockOpt.Symbol,
                    Name = stockOpt.Name,
                    IsIndex = stockOpt.IsIndex,
                    Aliases = aliases
                });
            }
            else
            {
                existing.Name = stockOpt.Name;
                existing.IsIndex = stockOpt.IsIndex;
                existing.Aliases = aliases;
            }
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<PriceBar>> GetPricesAsync(string symbol, DateOnly from, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Prices
            .AsNoTracking()
            .Where(x => x.Symbol == symbol && x.Date >= from)
            .OrderBy(x => x.Date)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<DailySentiment>> GetDailySentimentsAsync(string symbol, DateOnly from, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.DailySentiments
            .AsNoTracking()
            .Where(x => x.Symbol == symbol && x.TradingDay >= from)
            .OrderBy(x => x.TradingDay)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<NewsItem>> GetRecentNewsAsync(string symbol, int limit = 30, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.News
            .AsNoTracking()
            .Where(x => x.Symbol == symbol || x.Symbol == null)
            .OrderByDescending(x => x.PublishedAt)
            .Take(limit)
            .ToListAsync(ct);
    }

    public async Task SavePredictionAsync(Prediction prediction, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var existing = await db.Predictions.FirstOrDefaultAsync(
            x => x.Symbol == prediction.Symbol
                 && x.ForDate == prediction.ForDate
                 && x.ModelName == prediction.ModelName,
            ct);

        if (existing is null)
        {
            db.Predictions.Add(prediction);
        }
        else
        {
            existing.Direction = prediction.Direction;
            existing.Probability = prediction.Probability;
            existing.CreatedAt = prediction.CreatedAt;
            if (prediction.ActualDirection.HasValue)
            {
                existing.ActualDirection = prediction.ActualDirection;
            }
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<Prediction>> GetPredictionsAsync(string symbol, int limit = 30, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Predictions
            .AsNoTracking()
            .Where(x => x.Symbol == symbol)
            .OrderByDescending(x => x.ForDate)
            .Take(limit)
            .ToListAsync(ct);
    }

    public async Task UpdateActualDirectionsAsync(string symbol, IReadOnlyList<PriceBar> prices, CancellationToken ct = default)
    {
        if (prices.Count < 2)
        {
            return;
        }

        var ordered = prices.OrderBy(x => x.Date).ToList();
        var actualMap = new Dictionary<DateOnly, Direction>();
        for (int i = 1; i < ordered.Count; i++)
        {
            actualMap[ordered[i].Date] = ordered[i].AdjClose > ordered[i - 1].AdjClose
                ? Direction.Yukselis
                : Direction.Dusus;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var pending = await db.Predictions
            .Where(x => x.Symbol == symbol && x.ActualDirection == null)
            .ToListAsync(ct);

        bool changed = false;
        foreach (var pred in pending)
        {
            if (actualMap.TryGetValue(pred.ForDate, out var actual))
            {
                pred.ActualDirection = actual;
                changed = true;
            }
        }

        if (changed)
        {
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<DateOnly?> GetLastPriceDateAsync(string symbol, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Prices
            .AsNoTracking()
            .Where(x => x.Symbol == symbol)
            .MaxAsync(x => (DateOnly?)x.Date, ct);
    }

    public async Task<int> UpsertPricesAsync(IEnumerable<PriceBar> bars, CancellationToken ct = default)
    {
        var list = bars.ToList();
        if (list.Count == 0)
        {
            return 0;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var symbol = list[0].Symbol;
        var minDate = list.Min(x => x.Date);

        var existingMap = await db.Prices
            .Where(x => x.Symbol == symbol && x.Date >= minDate)
            .ToDictionaryAsync(x => x.Date, ct);

        int affected = 0;
        foreach (var bar in list)
        {
            if (existingMap.TryGetValue(bar.Date, out var current))
            {
                current.Open = bar.Open;
                current.High = bar.High;
                current.Low = bar.Low;
                current.Close = bar.Close;
                current.AdjClose = bar.AdjClose;
                current.Volume = bar.Volume;
            }
            else
            {
                db.Prices.Add(bar);
                affected++;
            }
        }

        await db.SaveChangesAsync(ct);
        return affected;
    }

    public async Task<int> InsertNewNewsAsync(IEnumerable<NewsItem> items, CancellationToken ct = default)
    {
        var list = items.DistinctBy(x => x.Url).ToList();
        if (list.Count == 0)
        {
            return 0;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var urls = list.Select(x => x.Url).ToList();
        var existingUrls = await db.News
            .Where(x => urls.Contains(x.Url))
            .Select(x => x.Url)
            .ToHashSetAsync(ct);

        var toInsert = list.Where(x => !existingUrls.Contains(x.Url)).ToList();
        if (toInsert.Count == 0)
        {
            return 0;
        }

        db.News.AddRange(toInsert);
        await db.SaveChangesAsync(ct);
        return toInsert.Count;
    }

    public async Task<IReadOnlyList<NewsItem>> GetNewsForDayAsync(string symbol, DateOnly tradingDay, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.News
            .Where(x => x.TradingDay == tradingDay && (x.Symbol == symbol || x.Symbol == null))
            .ToListAsync(ct);
    }

    public async Task UpdateNewsSentimentsAsync(IEnumerable<NewsItem> items, CancellationToken ct = default)
    {
        var list = items.Where(x => x.Id > 0).ToList();
        if (list.Count == 0)
        {
            return;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        foreach (var item in list)
        {
            db.News.Attach(item);
            db.Entry(item).Property(x => x.PredictedLabel).IsModified = true;
            db.Entry(item).Property(x => x.PPos).IsModified = true;
            db.Entry(item).Property(x => x.PNeg).IsModified = true;
            db.Entry(item).Property(x => x.PNeu).IsModified = true;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task UpsertDailySentimentAsync(DailySentiment sentiment, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var existing = await db.DailySentiments.FindAsync([sentiment.Symbol, sentiment.TradingDay], ct);
        if (existing is null)
        {
            db.DailySentiments.Add(sentiment);
        }
        else
        {
            existing.Score = sentiment.Score;
            existing.NewsCount = sentiment.NewsCount;
            existing.Ema3 = sentiment.Ema3;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task UpsertSourceStatusAsync(DataSourceStatus status, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var existing = await db.DataSourceStatuses.FindAsync([status.Source], ct);
        if (existing is null)
        {
            db.DataSourceStatuses.Add(status);
        }
        else
        {
            existing.LastSuccessAt = status.LastSuccessAt;
            existing.LastError = status.LastError;
            existing.RecordCount = status.RecordCount;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<DataSourceStatus>> GetSourceStatusesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.DataSourceStatuses
            .AsNoTracking()
            .OrderBy(x => x.Source)
            .ToListAsync(ct);
    }
}
