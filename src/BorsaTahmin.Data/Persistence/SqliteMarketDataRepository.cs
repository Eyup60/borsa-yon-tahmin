using System.Data;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Exceptions;
using BorsaTahmin.Core.Models;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Data.Alignment;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Data.Persistence;

public sealed class SqliteMarketDataRepository(
    IDbContextFactory<BorsaDbContext> dbFactory,
    IOptions<AppOptions> options) : IMarketDataRepository
{
    private const string InitialMigrationId = "20261218075500_InitialCreate";
    private const string MoreBistStocksMigrationId = "20261218083000_AddMoreBistStocks";
    private const string MultiAssetWealthMigrationId = "20261218100000_AddMultiAssetWealth";
    private const string EfProductVersion = "10.0.14";

    public async Task EnsureInitializedAsync(CancellationToken ct = default)
    {
        var dbPath = options.Value.ResolveDatabasePath();
        var dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await EnsureLegacyMigrationHistoryAsync(db, ct);
        await db.Database.MigrateAsync(ct);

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

    /// <summary>
    /// Daha önce EnsureCreated ile oluşturulmuş eski bir veritabanı varsa ilk migration'ı geçmişe işleyerek
    /// MigrateAsync'in "table already exists" hatası vermesini önler.
    /// </summary>
    private static async Task EnsureLegacyMigrationHistoryAsync(BorsaDbContext db, CancellationToken ct)
    {
        var conn = db.Database.GetDbConnection();
        var shouldClose = conn.State != ConnectionState.Open;
        if (shouldClose)
        {
            await conn.OpenAsync(ct);
        }

        try
        {
            static async Task<bool> TableExistsAsync(System.Data.Common.DbConnection connection, string tableName, CancellationToken token)
            {
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1;";
                var p = cmd.CreateParameter();
                p.ParameterName = "$name";
                p.Value = tableName;
                cmd.Parameters.Add(p);
                return await cmd.ExecuteScalarAsync(token) is not null;
            }

            if (!await TableExistsAsync(conn, "Stocks", ct) && !await TableExistsAsync(conn, "DailySentiments", ct))
            {
                return;
            }

            await using var createCmd = conn.CreateCommand();
            createCmd.CommandText = """
                CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
                    "MigrationId" TEXT NOT NULL CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY,
                    "ProductVersion" TEXT NOT NULL
                );
                """;
            await createCmd.ExecuteNonQueryAsync(ct);

            static async Task EnsureMigrationRecordedAsync(System.Data.Common.DbConnection connection, string migrationId, CancellationToken token)
            {
                await using var checkCmd = connection.CreateCommand();
                checkCmd.CommandText = """SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = $id LIMIT 1;""";
                var checkParam = checkCmd.CreateParameter();
                checkParam.ParameterName = "$id";
                checkParam.Value = migrationId;
                checkCmd.Parameters.Add(checkParam);
                if (await checkCmd.ExecuteScalarAsync(token) is not null)
                {
                    return;
                }

                await using var insertCmd = connection.CreateCommand();
                insertCmd.CommandText = """
                    INSERT OR IGNORE INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
                    VALUES ($id, $version);
                    """;
                var idParam = insertCmd.CreateParameter();
                idParam.ParameterName = "$id";
                idParam.Value = migrationId;
                insertCmd.Parameters.Add(idParam);
                var verParam = insertCmd.CreateParameter();
                verParam.ParameterName = "$version";
                verParam.Value = EfProductVersion;
                insertCmd.Parameters.Add(verParam);
                await insertCmd.ExecuteNonQueryAsync(token);
            }

            await EnsureMigrationRecordedAsync(conn, InitialMigrationId, ct);

            if (await TableExistsAsync(conn, "Stocks", ct))
            {
                await using var tuprsCmd = conn.CreateCommand();
                tuprsCmd.CommandText = "SELECT 1 FROM \"Stocks\" WHERE \"Symbol\" = 'TUPRS' LIMIT 1;";
                if (await tuprsCmd.ExecuteScalarAsync(ct) is not null)
                {
                    await EnsureMigrationRecordedAsync(conn, MoreBistStocksMigrationId, ct);
                }
            }

            if (await TableExistsAsync(conn, "WealthPortfolios", ct))
            {
                await EnsureMigrationRecordedAsync(conn, MultiAssetWealthMigrationId, ct);
            }
        }
        finally
        {
            if (shouldClose && conn.State == ConnectionState.Open)
            {
                await conn.CloseAsync();
            }
        }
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

    public async Task<Dictionary<string, List<PriceBar>>> GetPricesForSymbolsAsync(
        IEnumerable<string> symbols,
        DateOnly from,
        CancellationToken ct = default)
    {
        var symbolList = symbols
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var result = new Dictionary<string, List<PriceBar>>(StringComparer.OrdinalIgnoreCase);
        if (symbolList.Count == 0)
        {
            return result;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var bars = await db.Prices
            .AsNoTracking()
            .Where(x => symbolList.Contains(x.Symbol) && x.Date >= from)
            .OrderBy(x => x.Symbol)
            .ThenBy(x => x.Date)
            .ToListAsync(ct);

        foreach (var bar in bars)
        {
            if (!result.TryGetValue(bar.Symbol, out var list))
            {
                list = [];
                result[bar.Symbol] = list;
            }

            list.Add(bar);
        }

        return result;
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
            .OrderByDescending(x => x.Symbol == symbol)
            .ThenByDescending(x => x.PublishedAt)
            .Take(limit)
            .ToListAsync(ct);
    }

    public async Task<int> ReassignUnmatchedNewsSymbolsAsync(StockNewsMatcher matcher, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var unmatched = await db.News
            .Where(x => x.Symbol == null)
            .ToListAsync(ct);

        int updated = 0;
        foreach (var item in unmatched)
        {
            var matched = matcher.MatchSymbol(item.Headline);
            if (!string.IsNullOrWhiteSpace(matched))
            {
                item.Symbol = matched;
                updated++;
            }
        }

        if (updated > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        return updated;
    }

    public async Task<IReadOnlyList<(string? Symbol, DateOnly TradingDay)>> GetUnscoredNewsDaysAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.News
            .AsNoTracking()
            .Where(x => x.PPos == null || x.PNeg == null)
            .Select(x => new { x.Symbol, x.TradingDay })
            .Distinct()
            .ToListAsync(ct);

        return rows.Select(x => (x.Symbol, x.TradingDay)).ToList();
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
        var list = bars.Where(b => !string.IsNullOrWhiteSpace(b.Symbol)).ToList();
        if (list.Count == 0)
        {
            return 0;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        int affected = 0;

        foreach (var group in list.GroupBy(x => x.Symbol, StringComparer.OrdinalIgnoreCase))
        {
            var symbol = group.Key;
            var minDate = group.Min(x => x.Date);

            var existingMap = await db.Prices
                .Where(x => x.Symbol == symbol && x.Date >= minDate)
                .ToDictionaryAsync(x => x.Date, ct);

            foreach (var bar in group)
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
                    existingMap[bar.Date] = bar;
                    affected++;
                }
            }
        }

        await db.SaveChangesAsync(ct);
        return affected;
    }

    public async Task<int> InsertNewNewsAsync(IEnumerable<NewsItem> items, CancellationToken ct = default)
    {
        var inserted = await InsertAndReturnNewNewsAsync(items, ct);
        return inserted.Count;
    }

    public async Task<IReadOnlyList<NewsItem>> InsertAndReturnNewNewsAsync(IEnumerable<NewsItem> items, CancellationToken ct = default)
    {
        var list = items.DistinctBy(x => x.Url).ToList();
        if (list.Count == 0)
        {
            return [];
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var urls = list.Select(x => x.Url).ToList();
        var existingUrls = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chunk in urls.Chunk(500))
        {
            var chunkMatches = await db.News
                .Where(x => chunk.Contains(x.Url))
                .Select(x => x.Url)
                .ToListAsync(ct);
            existingUrls.UnionWith(chunkMatches);
        }

        var toInsert = list.Where(x => !existingUrls.Contains(x.Url)).ToList();
        if (toInsert.Count == 0)
        {
            return [];
        }

        db.News.AddRange(toInsert);
        await db.SaveChangesAsync(ct);
        return toInsert;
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
            if (status.LastSuccessAt.HasValue)
            {
                existing.LastSuccessAt = status.LastSuccessAt;
                existing.RecordCount = status.RecordCount;
            }

            existing.LastError = status.LastError;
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

    public async Task<(int PriceCount, int NewsCount)> GetTotalRecordCountsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var priceCount = await db.Prices.CountAsync(ct);
        var newsCount = await db.News.CountAsync(ct);
        return (priceCount, newsCount);
    }

    /// <summary>
    /// Veritabanındaki tüm haberleri duygu modeliyle toplu puanlar ve her hisse × işlem günü için
    /// <see cref="DailySentiment"/> (S_d, haber sayısı ve EMA3) değerlerini tek işlemde günceller.
    /// </summary>
    public async Task<(int ScoredNewsCount, int UpdatedSentimentDays)> RecalculateDailySentimentsAsync(
        ISentimentService? sentimentService,
        bool forceRescore = false,
        CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);

        List<NewsItem> allNews;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            allNews = await db.News
                .AsNoTracking()
                .OrderBy(x => x.TradingDay)
                .ThenBy(x => x.PublishedAt)
                .ToListAsync(ct);
        }

        if (allNews.Count == 0)
        {
            return (0, 0);
        }

        int scoredCount = 0;
        var modifiedNews = new List<NewsItem>();
        if (sentimentService is not null)
        {
            foreach (var item in allNews)
            {
                ct.ThrowIfCancellationRequested();
                if (!forceRescore && item.PPos.HasValue && item.PNeg.HasValue)
                {
                    continue;
                }

                try
                {
                    var pred = sentimentService.PredictSentiment(item.Headline);
                    item.PredictedLabel = pred.Label;
                    item.PPos = pred.PPos;
                    item.PNeg = pred.PNeg;
                    item.PNeu = pred.PNeu;
                    modifiedNews.Add(item);
                    scoredCount++;
                }
                catch (ModelNotFoundException)
                {
                    break;
                }
            }

            foreach (var chunk in modifiedNews.Chunk(500))
            {
                await UpdateNewsSentimentsAsync(chunk, ct);
            }
        }

        var generalByDay = new Dictionary<DateOnly, List<NewsItem>>();
        var stockByDay = new Dictionary<(string Symbol, DateOnly Day), List<NewsItem>>();
        foreach (var item in allNews)
        {
            if (string.IsNullOrWhiteSpace(item.Symbol))
            {
                if (!generalByDay.TryGetValue(item.TradingDay, out var genList))
                {
                    genList = [];
                    generalByDay[item.TradingDay] = genList;
                }

                genList.Add(item);
            }
            else
            {
                var key = (item.Symbol.Trim().ToUpperInvariant(), item.TradingDay);
                if (!stockByDay.TryGetValue(key, out var symList))
                {
                    symList = [];
                    stockByDay[key] = symList;
                }

                symList.Add(item);
            }
        }

        var nonIndexSymbols = options.Value.Stocks
            .Where(s => !s.IsIndex && !string.IsNullOrWhiteSpace(s.Symbol))
            .Select(s => s.Symbol.Trim().ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var activeKeys = new HashSet<(string Symbol, DateOnly Day)>();
        var computedSentiments = new List<DailySentiment>();

        foreach (var symbol in nonIndexSymbols)
        {
            var days = stockByDay.Keys
                .Where(k => string.Equals(k.Symbol, symbol, StringComparison.OrdinalIgnoreCase))
                .Select(k => k.Day)
                .Concat(generalByDay.Keys)
                .Distinct()
                .OrderBy(d => d)
                .ToList();

            double? prevEma = null;
            foreach (var day in days)
            {
                var dayItems = new List<NewsItem>();
                if (stockByDay.TryGetValue((symbol, day), out var symItems) && symItems.Count > 0)
                {
                    dayItems.AddRange(symItems);
                }
                else if (generalByDay.TryGetValue(day, out var genItems))
                {
                    dayItems.AddRange(genItems);
                }

                if (dayItems.Count == 0)
                {
                    continue;
                }

                double sumDiff = 0.0;
                foreach (var n in dayItems)
                {
                    float pPos = n.PPos ?? 0f;
                    float pNeg = n.PNeg ?? 0f;
                    sumDiff += (pPos - pNeg);
                }

                double score = Math.Round(Math.Clamp(sumDiff / dayItems.Count, -1.0, 1.0), 6);
                double ema3 = prevEma.HasValue
                    ? Math.Round((0.5 * score) + (0.5 * prevEma.Value), 6)
                    : score;
                prevEma = ema3;

                activeKeys.Add((symbol, day));
                computedSentiments.Add(new DailySentiment
                {
                    Symbol = symbol,
                    TradingDay = day,
                    Score = score,
                    NewsCount = dayItems.Count,
                    Ema3 = ema3
                });
            }
        }

        await using var writeDb = await dbFactory.CreateDbContextAsync(ct);
        var existingRows = await writeDb.DailySentiments.ToListAsync(ct);
        var existingMap = existingRows.ToDictionary(x => (x.Symbol.ToUpperInvariant(), x.TradingDay));

        if (forceRescore)
        {
            var obsolete = existingRows
                .Where(x => !activeKeys.Contains((x.Symbol.ToUpperInvariant(), x.TradingDay)))
                .ToList();
            if (obsolete.Count > 0)
            {
                writeDb.DailySentiments.RemoveRange(obsolete);
            }
        }

        foreach (var entry in computedSentiments)
        {
            if (existingMap.TryGetValue((entry.Symbol, entry.TradingDay), out var current))
            {
                current.Score = entry.Score;
                current.NewsCount = entry.NewsCount;
                current.Ema3 = entry.Ema3;
            }
            else
            {
                writeDb.DailySentiments.Add(entry);
            }
        }

        await writeDb.SaveChangesAsync(ct);
        return (scoredCount, computedSentiments.Count);
    }
}
