using System.ComponentModel;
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

    private ChartViewModel? _viewModel;
    private ScottPlot.Plottables.VerticalLine? _hoverLine;

    public PriceChartView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as ChartViewModel);
        PricePlot.PointerMoved += OnPricePlotPointerMoved;
        PricePlot.PointerExited += (_, _) => HideHover();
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
        if (e.PropertyName == nameof(ChartViewModel.Bars))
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
        PricePlot.Plot.Clear();
        VolumePlot.Plot.Clear();
        _hoverLine = null;

        if (bars.Count > 0)
        {
            var candles = bars
                .Select(b => new ScottPlot.OHLC(
                    (double)b.Open, (double)b.High, (double)b.Low, (double)b.Close,
                    b.Date.ToDateTime(TimeOnly.MinValue), TimeSpan.FromDays(1)))
                .ToList();
            PricePlot.Plot.Add.Candlestick(candles);
            PricePlot.Plot.Axes.DateTimeTicksBottom();
            PricePlot.Plot.Axes.AutoScale();

            // Farenin üzerinde olduğu günü gösteren dikey çizgi; başta gizli.
            _hoverLine = PricePlot.Plot.Add.VerticalLine(0);
            _hoverLine.IsVisible = false;

            var positions = bars.Select(b => b.Date.ToDateTime(TimeOnly.MinValue).ToOADate()).ToArray();
            var volumes = bars.Select(b => (double)b.Volume).ToArray();
            VolumePlot.Plot.Add.Bars(positions, volumes);
            VolumePlot.Plot.Axes.DateTimeTicksBottom();
            VolumePlot.Plot.Axes.AutoScale();
        }

        PricePlot.Refresh();
        VolumePlot.Refresh();
    }
}
