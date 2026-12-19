using System.ComponentModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using BorsaTahmin.App.ViewModels;

namespace BorsaTahmin.App.Views;

/// <summary>
/// ScottPlot kontrolü bağlama (binding) desteklemediği için çizim burada yapılır:
/// ViewModel'deki Bars değişince grafik yeniden çizilir. İş mantığı (en yakın gün, bilgi metni) ViewModel'dedir;
/// burada yalnızca fare konumu tarihe çevrilir ve dikey çizgi taşınır (UI-03).
/// </summary>
public partial class PriceChartView : UserControl
{
    // OADate'in geçerli aralığı; grafiğin boş kenarlarında koordinat bu aralığın dışına çıkabilir.
    private const double MinOaDate = -657435.0;
    private const double MaxOaDate = 2958465.99999999;

    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private ChartViewModel? _viewModel;
    private ScottPlot.Plottables.VerticalLine? _hoverLine;

    public PriceChartView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as ChartViewModel);
        PricePlot.PointerMoved += OnPricePlotPointerMoved;
        PricePlot.PointerExited += (_, _) => HideHover();
        ConfigurePlots();
    }

    /// <summary>Eksen ve renk ayarları bir kez yapılır; Redraw yalnızca veriyi değiştirir.</summary>
    private void ConfigurePlots()
    {
        var price = PricePlot.Plot;
        ChartTheme.Apply(price, PricePadding);
        // Fiyat ekseni sağda; tarih etiketleri yalnızca alttaki hacim grafiğinde gösterilir.
        price.Grid.YAxis = price.Axes.Right;
        price.Axes.Left.IsVisible = false;
        price.Axes.Bottom.IsVisible = false;

        var volume = VolumePlot.Plot;
        volume.Axes.DateTimeTicksBottom().TickGenerator = new ScottPlot.TickGenerators.DateTimeAutomatic
        {
            LabelFormatter = date => date.ToString("d MMM", Turkish),
            MaxTickCount = 8,
        };
        ChartTheme.Apply(volume, VolumePadding);
        volume.Axes.Left.IsVisible = false;
        volume.HideGrid();
    }

    private void Attach(ChartViewModel? viewModel)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = viewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        Redraw();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ChartViewModel.Bars) or nameof(ChartViewModel.Sentiments) or nameof(ChartViewModel.ShowSentimentAxis))
        {
            Redraw();
        }
    }

    private void OnPricePlotPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_viewModel is not { HasData: true })
        {
            return;
        }

        var position = e.GetPosition(PricePlot);
        var scale = PricePlot.DisplayScale;
        var pixel = new ScottPlot.Pixel((float)(position.X * scale), (float)(position.Y * scale));
        var x = PricePlot.Plot.GetCoordinates(pixel).X;

        var bar = double.IsFinite(x) && x is > MinOaDate and < MaxOaDate
            ? _viewModel.UpdateHover(DateTime.FromOADate(x))
            : _viewModel.UpdateHover(null);

        if (_hoverLine is not null)
        {
            _hoverLine.IsVisible = bar is not null;
            if (bar is not null)
            {
                _hoverLine.X = bar.Date.ToDateTime(TimeOnly.MinValue).ToOADate();
            }

            PricePlot.Refresh();
        }
    }

    private void HideHover()
    {
        _viewModel?.UpdateHover(null);
        if (_hoverLine is { IsVisible: true })
        {
            _hoverLine.IsVisible = false;
            PricePlot.Refresh();
        }
    }

    private void Redraw()
    {
        var bars = _viewModel?.Bars ?? [];
        var sentiments = _viewModel?.Sentiments ?? [];
        var showSentiment = _viewModel is { ShowSentimentAxis: true } && sentiments.Count > 0 && bars.Count > 0;

        PricePlot.Plot.Clear();
        VolumePlot.Plot.Clear();
        _hoverLine = null;

        PricePlot.Plot.Axes.Left.IsVisible = showSentiment;
        PricePlot.Plot.Layout.Fixed(showSentiment ? PricePaddingWithSentiment : PricePadding);
        VolumePlot.Plot.Layout.Fixed(showSentiment ? VolumePaddingWithSentiment : VolumePadding);

        if (bars.Count > 0)
        {
            var candles = PricePlot.Plot.Add.Candlestick(bars
                .Select(b => new ScottPlot.OHLC(
                    (double)b.Open, (double)b.High, (double)b.Low, (double)b.Close,
                    b.Date.ToDateTime(TimeOnly.MinValue), TimeSpan.FromDays(1)))
                .ToList());
            candles.RisingColor = ChartTheme.Rising;
            candles.FallingColor = ChartTheme.Falling;

            candles.Axes.YAxis = PricePlot.Plot.Axes.Right;
            PricePlot.Plot.Axes.AutoScale();

            // UI-11: İkincil sol eksende günlük duygu skoru [-1, +1]
            if (showSentiment)
            {
                PricePlot.Plot.Axes.Left.TickLabelStyle.ForeColor = ChartTheme.Sentiment;
                var zeroLine = PricePlot.Plot.Add.HorizontalLine(0, 1, ChartTheme.SentimentZero, ScottPlot.LinePattern.Dotted);
                zeroLine.Axes.YAxis = PricePlot.Plot.Axes.Left;

                var orderedSentiments = sentiments.OrderBy(s => s.TradingDay).ToList();
                var sx = orderedSentiments.Select(s => s.TradingDay.ToDateTime(TimeOnly.MinValue).ToOADate()).ToArray();
                var sy = HesaplaDuyguEgrisi(orderedSentiments);

                var scatter = PricePlot.Plot.Add.Scatter(sx, sy, ChartTheme.Sentiment);
                scatter.LineWidth = 2.0f;
                scatter.MarkerSize = 2.5f;
                scatter.Axes.YAxis = PricePlot.Plot.Axes.Left;

                PricePlot.Plot.Axes.SetLimitsY(-1.05, 1.05, PricePlot.Plot.Axes.Left);
            }

            // Farenin üzerinde olduğu günü gösteren dikey çizgi; başta gizli.
            _hoverLine = PricePlot.Plot.Add.VerticalLine(0, 1, ChartTheme.HoverLine, ScottPlot.LinePattern.Dashed);
            _hoverLine.IsVisible = false;

            var positions = bars.Select(b => b.Date.ToDateTime(TimeOnly.MinValue).ToOADate()).ToArray();
            var volumes = bars.Select(b => (double)b.Volume).ToArray();
            var volumeBars = VolumePlot.Plot.Add.Bars(positions, volumes);
            volumeBars.Color = ChartTheme.Volume;
            foreach (var bar in volumeBars.Bars)
            {
                bar.LineWidth = 0;
            }

            VolumePlot.Plot.Axes.SetLimitsY(0, volumes.Max() * 1.1);

            // İki grafik aynı tarih aralığını gösterir; böylece hacim çubukları mumların tam altına düşer.
            var xMin = positions[0] - 1;
            var xMax = positions[^1] + 1;
            PricePlot.Plot.Axes.SetLimitsX(xMin, xMax);
            VolumePlot.Plot.Axes.SetLimitsX(xMin, xMax);
        }

        PricePlot.Refresh();
        VolumePlot.Refresh();
    }

    /// <summary>
    /// Duygu eksenini yumuşatılmış EMA3 serisiyle üretir; veritabanında Ema3 eksikse
    /// kronolojik olarak (alpha = 0,5) hesaplar ve [-1, +1] aralığına kırpar.
    /// </summary>
    internal static double[] HesaplaDuyguEgrisi(IReadOnlyList<BorsaTahmin.Core.Entities.DailySentiment> orderedSentiments)
    {
        var sonuc = new double[orderedSentiments.Count];
        double? oncekiEma = null;

        for (int i = 0; i < orderedSentiments.Count; i++)
        {
            var s = orderedSentiments[i];
            double deger;
            if (s.Ema3 is { } ema && double.IsFinite(ema))
            {
                deger = ema;
            }
            else
            {
                deger = oncekiEma.HasValue
                    ? (0.5 * s.Score) + (0.5 * oncekiEma.Value)
                    : s.Score;
            }

            deger = Math.Clamp(deger, -1.0, 1.0);
            sonuc[i] = deger;
            oncekiEma = deger;
        }

        return sonuc;
    }

    // Sol/sağ boşluklar iki grafikte aynı olmalı ki tarihler hizalansın.
    private static readonly ScottPlot.PixelPadding PricePadding = new(8, 64, 6, 8);
    private static readonly ScottPlot.PixelPadding VolumePadding = new(8, 64, 26, 4);
    private static readonly ScottPlot.PixelPadding PricePaddingWithSentiment = new(46, 64, 6, 8);
    private static readonly ScottPlot.PixelPadding VolumePaddingWithSentiment = new(46, 64, 26, 4);

    /// <summary>Grafik renkleri; App.axaml'daki koyu temayla aynı.</summary>
    private static class ChartTheme
    {
        public static readonly ScottPlot.Color Card = ScottPlot.Color.FromHex("#1E1F24");
        public static readonly ScottPlot.Color Grid = ScottPlot.Color.FromHex("#2A2C33");
        public static readonly ScottPlot.Color Label = ScottPlot.Color.FromHex("#8B8F9A");
        public static readonly ScottPlot.Color Rising = ScottPlot.Color.FromHex("#9EEADF");
        public static readonly ScottPlot.Color Falling = ScottPlot.Color.FromHex("#B9A3F7");
        public static readonly ScottPlot.Color Sentiment = ScottPlot.Color.FromHex("#D9F99D");
        public static readonly ScottPlot.Color SentimentZero = ScottPlot.Color.FromHex("#5C606B");
        public static readonly ScottPlot.Color Volume = ScottPlot.Color.FromHex("#3A3C44");
        public static readonly ScottPlot.Color HoverLine = ScottPlot.Color.FromHex("#6B6F7A");

        public static void Apply(ScottPlot.Plot plot, ScottPlot.PixelPadding padding)
        {
            plot.FigureBackground.Color = Card;
            plot.DataBackground.Color = Card;
            plot.Axes.Color(Label);
            plot.Axes.FrameWidth(0);
            foreach (var axis in new ScottPlot.IAxis[] { plot.Axes.Left, plot.Axes.Right, plot.Axes.Top, plot.Axes.Bottom })
            {
                axis.MajorTickStyle.Length = 0;
                axis.MinorTickStyle.Length = 0;
            }

            plot.Grid.XAxisStyle.IsVisible = false;
            plot.Grid.YAxisStyle.MajorLineStyle.Color = Grid;
            plot.Grid.YAxisStyle.MajorLineStyle.Pattern = ScottPlot.LinePattern.Dashed;
            plot.Layout.Fixed(padding);
        }
    }
}
