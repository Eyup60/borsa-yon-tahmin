namespace BorsaTahmin.Core.Wealth;

public sealed record TermDepositCalculation(
    decimal Principal,
    decimal GrossInterest,
    decimal WithholdingTax,
    decimal NetInterest,
    decimal MaturityTotal);

public sealed record BesCalculation(
    decimal ParticipantAmount,
    decimal StateContribution,
    decimal TotalAmount);

public sealed record ComputedWealthHolding(
    Guid PortfolioId,
    Guid AssetId,
    string Symbol,
    string Name,
    AssetClass AssetClass,
    AssetCategoryGroup Group,
    string Currency,
    decimal TotalQuantity,
    decimal AvgCostNative,
    decimal AvgCostTry,
    decimal CurrentPriceNative,
    decimal CurrentFxToTry,
    decimal MarketValueNative,
    decimal MarketValueTry,
    decimal UnrealizedPnlNative,
    double UnrealizedPnlPercentNative,
    decimal UnrealizedPnlTry,
    double UnrealizedPnlPercentTry,
    decimal RealizedPnlTry,
    decimal ProjectedNetYieldTry,
    decimal StateContributionTry);

public sealed record WealthLedgerSummary(
    IReadOnlyList<ComputedWealthHolding> Holdings,
    IReadOnlyDictionary<Guid, decimal> RealizedPnlByTransactionId,
    decimal TotalRealizedPnlTry,
    decimal TotalInvestedTry,
    decimal CashProceedsFromSellsTry);

public static class WealthCalculators
{
    public static TermDepositCalculation CalculateTermDepositNetReturn(
        decimal principal,
        decimal annualRatePercent,
        int maturityDays,
        decimal withholdingTaxPercent)
    {
        if (principal <= 0m || annualRatePercent <= 0m || maturityDays <= 0)
        {
            return new TermDepositCalculation(Math.Max(0m, principal), 0m, 0m, 0m, Math.Max(0m, principal));
        }

        var gross = Math.Round(principal * (annualRatePercent / 100m) * (maturityDays / 365m), 2);
        var taxRate = Math.Clamp(withholdingTaxPercent, 0m, 100m) / 100m;
        var tax = Math.Round(gross * taxRate, 2);
        var net = Math.Round(gross - tax, 2);
        return new TermDepositCalculation(Math.Round(principal, 2), gross, tax, net, Math.Round(principal + net, 2));
    }

    public static BesCalculation CalculateBesSummary(
        decimal participantAmount,
        decimal stateContributionRatePercent = 30m)
    {
        if (participantAmount <= 0m)
        {
            return new BesCalculation(0m, 0m, 0m);
        }

        var rate = Math.Clamp(stateContributionRatePercent, 0m, 100m) / 100m;
        var state = Math.Round(participantAmount * rate, 2);
        return new BesCalculation(Math.Round(participantAmount, 2), state, Math.Round(participantAmount + state, 2));
    }

    /// <summary>
    /// İşlem defterindeki tüm hareketleri zaman sırasıyla işleyerek ağırlıklı ortalama maliyeti (hem kendi para birimi hem tarihî kur kilitli TL) hesaplar.
    /// </summary>
    public static IReadOnlyList<ComputedWealthHolding> ComputeHoldings(
        IEnumerable<WealthTransaction> transactions,
        IReadOnlyDictionary<Guid, WealthAsset> assets,
        IReadOnlyDictionary<string, AssetQuote> quotes,
        IReadOnlyDictionary<string, decimal> fxToTry)
        => ComputeLedgerSummary(transactions, assets, quotes, fxToTry).Holdings;

    /// <summary>
    /// Açık pozisyonlara ek olarak gerçekleşen K/Z, toplam yatırılan sermaye ve satımlardan doğan nakit bakiyeyi hesaplar.
    /// </summary>
    public static WealthLedgerSummary ComputeLedgerSummary(
        IEnumerable<WealthTransaction> transactions,
        IReadOnlyDictionary<Guid, WealthAsset> assets,
        IReadOnlyDictionary<string, AssetQuote> quotes,
        IReadOnlyDictionary<string, decimal> fxToTry)
    {
        var states = new Dictionary<(Guid PortfolioId, Guid AssetId), HoldingAccumulator>();
        var realizedByTx = new Dictionary<Guid, decimal>();
        decimal totalRealizedTry = 0m;
        decimal totalInvestedTry = 0m;
        decimal cashProceedsFromSellsTry = 0m;

        foreach (var tx in transactions.OrderBy(t => t.ExecutedAtUtc).ThenBy(t => t.Id))
        {
            if (!assets.TryGetValue(tx.AssetId, out var asset))
            {
                continue;
            }

            var key = (tx.PortfolioId, tx.AssetId);
            if (!states.TryGetValue(key, out var acc))
            {
                acc = new HoldingAccumulator();
                states[key] = acc;
            }

            var fx = tx.FxRateToTry > 0m ? tx.FxRateToTry : ResolveCurrencyRate(tx.TransactionCurrency, fxToTry);
            var unitPrice = tx.UnitPrice > 0m ? tx.UnitPrice : (asset.AssetClass == AssetClass.Cash ? 1m : 0m);
            var fee = Math.Max(0m, tx.FeeAmount);

            switch (tx.TransactionType)
            {
                case WealthTransactionType.Buy:
                case WealthTransactionType.Deposit:
                {
                    if (tx.Quantity <= 0m)
                    {
                        break;
                    }

                    var grossTx = (tx.Quantity * unitPrice) + fee;
                    var grossTry = grossTx * fx;
                    var grossNative = string.Equals(tx.TransactionCurrency, asset.Currency, StringComparison.OrdinalIgnoreCase)
                        ? grossTx
                        : ResolveCurrencyRate(asset.Currency, fxToTry) is var assetFx && assetFx > 0m
                            ? grossTry / assetFx
                            : grossTx;
                    acc.Quantity += tx.Quantity;
                    acc.TotalCostNative += grossNative;
                    acc.TotalCostTry += grossTry;
                    acc.LastTxUnitPrice = unitPrice;
                    acc.LastTxFx = fx;
                    totalInvestedTry += grossTry;

                    if (asset.AssetClass == AssetClass.TermDeposit && tx.AnnualInterestRate is > 0m && tx.MaturityDays is > 0)
                    {
                        var calc = CalculateTermDepositNetReturn(
                            tx.Quantity * unitPrice,
                            tx.AnnualInterestRate.Value,
                            tx.MaturityDays.Value,
                            tx.WithholdingTaxRate ?? 10m);
                        acc.ProjectedNetYieldTry += calc.NetInterest * fx;
                    }

                    if (asset.AssetClass == AssetClass.BesOks)
                    {
                        var bes = CalculateBesSummary(tx.Quantity * unitPrice, tx.StateContributionRate ?? 30m);
                        acc.StateContributionTry += bes.StateContribution * fx;
                    }

                    break;
                }
                case WealthTransactionType.Sell:
                case WealthTransactionType.Withdraw:
                {
                    if (tx.Quantity <= 0m || acc.Quantity <= 0m)
                    {
                        break;
                    }

                    var soldQty = Math.Min(tx.Quantity, acc.Quantity);
                    var avgNative = acc.Quantity > 0m ? acc.TotalCostNative / acc.Quantity : 0m;
                    var avgTry = acc.Quantity > 0m ? acc.TotalCostTry / acc.Quantity : 0m;

                    var proceedsTry = (soldQty * unitPrice - fee) * fx;
                    var txRealized = Math.Round(proceedsTry - (avgTry * soldQty), 2);
                    acc.RealizedPnlTry += txRealized;
                    totalRealizedTry += txRealized;
                    realizedByTx[tx.Id] = txRealized;

                    if (tx.TransactionType == WealthTransactionType.Sell && asset.AssetClass != AssetClass.Cash)
                    {
                        cashProceedsFromSellsTry += Math.Round(proceedsTry, 2);
                    }
                    else if (tx.TransactionType == WealthTransactionType.Withdraw)
                    {
                        totalInvestedTry = Math.Max(0m, totalInvestedTry - (avgTry * soldQty));
                    }

                    acc.Quantity -= soldQty;
                    if (acc.Quantity <= 0.00000001m)
                    {
                        acc.Quantity = 0m;
                        acc.TotalCostNative = 0m;
                        acc.TotalCostTry = 0m;
                        acc.ProjectedNetYieldTry = 0m;
                        acc.StateContributionTry = 0m;
                    }
                    else
                    {
                        var prevQty = acc.Quantity + soldQty;
                        var remainingRatio = prevQty > 0m ? acc.Quantity / prevQty : 0m;
                        acc.TotalCostNative = Math.Max(0m, avgNative * acc.Quantity);
                        acc.TotalCostTry = Math.Max(0m, avgTry * acc.Quantity);
                        acc.ProjectedNetYieldTry = Math.Max(0m, acc.ProjectedNetYieldTry * remainingRatio);
                        acc.StateContributionTry = Math.Max(0m, acc.StateContributionTry * remainingRatio);
                    }

                    break;
                }
                case WealthTransactionType.Dividend:
                case WealthTransactionType.Interest:
                {
                    var incomeNative = tx.Quantity > 0m && unitPrice > 0m ? tx.Quantity * unitPrice : tx.UnitPrice;
                    var incomeTry = Math.Round(Math.Max(0m, incomeNative - fee) * fx, 2);
                    acc.RealizedPnlTry += incomeTry;
                    totalRealizedTry += incomeTry;
                    cashProceedsFromSellsTry += incomeTry;
                    realizedByTx[tx.Id] = incomeTry;
                    break;
                }
                case WealthTransactionType.Fee:
                {
                    var totalFee = fee > 0m ? fee : Math.Max(0m, tx.Quantity * unitPrice);
                    var feeTry = Math.Round(totalFee * fx, 2);
                    acc.RealizedPnlTry -= feeTry;
                    totalRealizedTry -= feeTry;
                    realizedByTx[tx.Id] = -feeTry;
                    break;
                }
                case WealthTransactionType.Split:
                {
                    if (tx.Quantity > 0m)
                    {
                        acc.Quantity += tx.Quantity;
                    }

                    break;
                }
            }
        }

        var holdings = new List<ComputedWealthHolding>();
        foreach (var ((portfolioId, assetId), acc) in states)
        {
            if (acc.Quantity <= 0.00000001m || !assets.TryGetValue(assetId, out var asset))
            {
                continue;
            }

            var avgCostNative = acc.Quantity > 0m ? acc.TotalCostNative / acc.Quantity : 0m;
            var avgCostTry = acc.Quantity > 0m ? acc.TotalCostTry / acc.Quantity : 0m;

            var currentFx = ResolveCurrencyRate(asset.Currency, fxToTry);
            decimal currentPriceNative;
            if (asset.AssetClass == AssetClass.Cash)
            {
                currentPriceNative = 1m;
            }
            else if (quotes.TryGetValue(asset.Symbol, out var quote) && quote.Price > 0m)
            {
                currentPriceNative = quote.Price;
                if (string.Equals(quote.Currency, "TRY", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(asset.Currency, "TRY", StringComparison.OrdinalIgnoreCase)
                    && currentFx > 0m)
                {
                    currentPriceNative = quote.Price / currentFx;
                }
            }
            else if (asset.AssetClass == AssetClass.Forex)
            {
                currentPriceNative = 1m;
            }
            else
            {
                currentPriceNative = acc.LastTxUnitPrice > 0m ? acc.LastTxUnitPrice : avgCostNative;
            }

            decimal marketValueNative = Math.Round(acc.Quantity * currentPriceNative, 4);
            decimal marketValueTry;
            if (quotes.TryGetValue(asset.Symbol, out var q2) && q2.PriceTry > 0m)
            {
                marketValueTry = Math.Round(acc.Quantity * q2.PriceTry, 2);
            }
            else
            {
                marketValueTry = Math.Round(marketValueNative * currentFx, 2);
            }

            if (asset.AssetClass == AssetClass.TermDeposit)
            {
                marketValueTry = Math.Round(marketValueTry + acc.ProjectedNetYieldTry, 2);
            }
            else if (asset.AssetClass == AssetClass.BesOks)
            {
                marketValueTry = Math.Round(marketValueTry + acc.StateContributionTry, 2);
            }

            var unrealizedNative = Math.Round(marketValueNative - acc.TotalCostNative, 2);
            var unrealizedPctNative = acc.TotalCostNative > 0m
                ? (double)(unrealizedNative / acc.TotalCostNative * 100m)
                : 0.0;

            var unrealizedTry = Math.Round(marketValueTry - acc.TotalCostTry, 2);
            var unrealizedPctTry = acc.TotalCostTry > 0m
                ? (double)(unrealizedTry / acc.TotalCostTry * 100m)
                : 0.0;

            holdings.Add(new ComputedWealthHolding(
                PortfolioId: portfolioId,
                AssetId: assetId,
                Symbol: asset.Symbol,
                Name: asset.Name,
                AssetClass: asset.AssetClass,
                Group: WealthAssetMetadata.GetGroup(asset.AssetClass),
                Currency: asset.Currency,
                TotalQuantity: Math.Round(acc.Quantity, 6),
                AvgCostNative: Math.Round(avgCostNative, 4),
                AvgCostTry: Math.Round(avgCostTry, 4),
                CurrentPriceNative: Math.Round(currentPriceNative, 4),
                CurrentFxToTry: Math.Round(currentFx, 4),
                MarketValueNative: Math.Round(marketValueNative, 2),
                MarketValueTry: marketValueTry,
                UnrealizedPnlNative: unrealizedNative,
                UnrealizedPnlPercentNative: unrealizedPctNative,
                UnrealizedPnlTry: unrealizedTry,
                UnrealizedPnlPercentTry: unrealizedPctTry,
                RealizedPnlTry: Math.Round(acc.RealizedPnlTry, 2),
                ProjectedNetYieldTry: Math.Round(acc.ProjectedNetYieldTry, 2),
                StateContributionTry: Math.Round(acc.StateContributionTry, 2)));
        }

        var ordered = holdings
            .OrderByDescending(h => h.MarketValueTry)
            .ThenBy(h => h.Symbol, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new WealthLedgerSummary(
            ordered,
            realizedByTx,
            Math.Round(totalRealizedTry, 2),
            Math.Round(totalInvestedTry, 2),
            Math.Round(cashProceedsFromSellsTry, 2));
    }

    public static decimal ResolveCurrencyRate(string? currency, IReadOnlyDictionary<string, decimal> fxToTry)
    {
        if (string.IsNullOrWhiteSpace(currency) || string.Equals(currency, "TRY", StringComparison.OrdinalIgnoreCase))
        {
            return 1m;
        }

        return fxToTry.TryGetValue(currency.Trim().ToUpperInvariant(), out var rate) && rate > 0m
            ? rate
            : 1m;
    }

    private sealed class HoldingAccumulator
    {
        public decimal Quantity { get; set; }
        public decimal TotalCostNative { get; set; }
        public decimal TotalCostTry { get; set; }
        public decimal LastTxUnitPrice { get; set; }
        public decimal LastTxFx { get; set; } = 1m;
        public decimal RealizedPnlTry { get; set; }
        public decimal ProjectedNetYieldTry { get; set; }
        public decimal StateContributionTry { get; set; }
    }
}
