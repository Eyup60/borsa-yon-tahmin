using System.ComponentModel;
using System.Globalization;
using Avalonia.Controls;
using BorsaTahmin.App.ViewModels;
using BorsaTahmin.Core.Models;

namespace BorsaTahmin.App.Views;

/// <summary>Model Karşılaştırma sayfasındaki Tahmin Geçmişi Grafiği (UI-12).</summary>
public partial class PredictionHistoryChartView : UserControl
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private PredictionPanelViewModel? _viewModel;

    public PredictionHistoryChartView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as PredictionPanelViewModel);
        ConfigurePlot();
    }

    private void ConfigurePlot()
    {
        var plot = HistoryPlot.Plot;
        plot.FigureBackground.Color = HistoryTheme.Card;
        plot.DataBackground.Color = HistoryTheme.Card;
        plot.Axes.Color(HistoryTheme.Label);
        plot.Axes.FrameWidth(0);

        foreach (var axis in new ScottPlot.IAxis[] { plot.Axes.Left, plot.Axes.Right, plot.Axes.Top, plot.Axes.Bottom })
        {
            axis.MajorTickStyle.Length = 0;
            axis.MinorTickStyle.Length = 0;
        }

        plot.Axes.Right.IsVisible = false;
        plot.Axes.Top.IsVisible = false;
        plot.Grid.XAxisStyle.IsVisible = false;
        plot.Grid.YAxisStyle.MajorLineStyle.Color = HistoryTheme.Grid;
        plot.Grid.YAxisStyle.MajorLineStyle.Pattern = ScottPlot.LinePattern.Dashed;
        plot.Layout.Fixed(new ScottPlot.PixelPadding(42, 16, 26, 8));
    }

    private void Attach(PredictionPanelViewModel? viewModel)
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
        if (e.PropertyName == nameof(PredictionPanelViewModel.HistoryPoints))
        {
            Redraw();
        }
    }

    private void Redraw()
    {
        var plot = HistoryPlot.Plot;
        plot.Clear();

        var points = _viewModel?.HistoryPoints ?? [];
        if (points.Count > 0)
        {
            plot.Add.HorizontalLine(0, 1, HistoryTheme.ZeroLine, ScottPlot.LinePattern.Dotted);

            var bars = new List<ScottPlot.Bar>(points.Count);
            var ticks = new ScottPlot.TickGenerators.NumericManual();
            int step = Math.Max(1, points.Count / 8);

            for (int i = 0; i < points.Count; i++)
            {
                var p = points[i];
                double val = p.Direction == Direction.Yukselis ? p.Probability : -p.Probability;
                var color = !p.ActualDirection.HasValue
                    ? HistoryTheme.Pending
                    : p.ActualDirection.Value == p.Direction
                        ? HistoryTheme.Hit
                        : HistoryTheme.Miss;

                bars.Add(new ScottPlot.Bar
                {
                    Position = i,
                    Value = val,
                    FillColor = color,
                    LineWidth = 0,
                    Size = 0.62,
                });

                if (i % step == 0 || i == points.Count - 1)
                {
                    ticks.AddMajor(i, p.ForDate.ToString("dd MMM", Turkish));
                }
            }

            plot.Add.Bars(bars);
            plot.Axes.Bottom.TickGenerator = ticks;
            plot.Axes.SetLimitsX(-0.7, points.Count - 0.3);
            plot.Axes.SetLimitsY(-1.05, 1.05);
        }

        HistoryPlot.Refresh();
    }

    private static class HistoryTheme
    {
        public static readonly ScottPlot.Color Card = ScottPlot.Color.FromHex("#24262C");
        public static readonly ScottPlot.Color Grid = ScottPlot.Color.FromHex("#2E3139");
        public static readonly ScottPlot.Color Label = ScottPlot.Color.FromHex("#8B8F9A");
        public static readonly ScottPlot.Color ZeroLine = ScottPlot.Color.FromHex("#5C606B");
        public static readonly ScottPlot.Color Hit = ScottPlot.Color.FromHex("#34D399");
        public static readonly ScottPlot.Color Miss = ScottPlot.Color.FromHex("#F87171");
        public static readonly ScottPlot.Color Pending = ScottPlot.Color.FromHex("#9EEADF");
    }
}
