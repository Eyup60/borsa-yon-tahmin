using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BorsaTahmin.App.Services;
using BorsaTahmin.App.ViewModels;

namespace BorsaTahmin.App.Views;

public partial class MainWindow : Window
{
    private readonly WindowNotificationManager _notifications;
    private MainWindowViewModel? _viewModel;

    public MainWindow()
    {
        InitializeComponent();

        // Akıllı uyarılar sağ üstte kısa bildirim olarak görünür, 8 saniye sonra kaybolur.
        _notifications = new WindowNotificationManager(this)
        {
            Position = NotificationPosition.TopRight,
            MaxItems = 3,
            Margin = new Thickness(0, 64, 12, 0),
        };
        DataContextChanged += (_, _) => Attach(DataContext as MainWindowViewModel);
        SizeChanged += (_, _) => ScheduleGuideSpotlightRefresh();
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
    }

    private void Attach(MainWindowViewModel? viewModel)
    {
        if (_viewModel is not null)
        {
            _viewModel.Alerts.AlertRaised -= OnAlert;
            _viewModel.Auth.PropertyChanged -= OnAuthPropertyChanged;
            _viewModel.Guide.PropertyChanged -= OnGuidePropertyChanged;
            _viewModel.Guide.SpotlightRefreshRequested = null;
            _viewModel.DataSources.PickArchiveFileAsync = null;
        }

        _viewModel = viewModel;
        if (_viewModel is not null)
        {
            _viewModel.Alerts.AlertRaised += OnAlert;
            _viewModel.Auth.PropertyChanged += OnAuthPropertyChanged;
            _viewModel.Guide.PropertyChanged += OnGuidePropertyChanged;
            _viewModel.Guide.SpotlightRefreshRequested = ScheduleGuideSpotlightRefresh;
            _viewModel.DataSources.PickArchiveFileAsync = PickArchiveFileAsync;
            ScheduleGuideSpotlightRefresh();
        }
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is not { Auth.IsAuthenticated: true, Guide.IsVisible: true })
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter:
                _viewModel.Guide.NextStepCommand.Execute(null);
                e.Handled = true;
                break;

            case Key.Right:
            case Key.Space when _viewModel.Guide.IsTourPhase:
                if (_viewModel.Guide.IsTourPhase)
                {
                    _viewModel.Guide.NextStepCommand.Execute(null);
                    e.Handled = true;
                }
                break;

            case Key.Left:
            case Key.Back:
                if (_viewModel.Guide.IsTourPhase)
                {
                    _viewModel.Guide.PreviousStepCommand.Execute(null);
                    e.Handled = true;
                }
                break;

            case Key.Escape:
                _viewModel.Guide.SkipOrCloseCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    private void OnGuidePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppGuideViewModel.IsVisible)
            or nameof(AppGuideViewModel.IsTourPhase)
            or nameof(AppGuideViewModel.CurrentStepIndex)
            or nameof(AppGuideViewModel.ActiveTargetName))
        {
            ScheduleGuideSpotlightRefresh();
        }
    }

    internal void ScheduleGuideSpotlightRefresh()
    {
        Dispatcher.UIThread.Post(UpdateGuideSpotlight, DispatcherPriority.Render);
    }

    internal void UpdateGuideSpotlight()
    {
        if (_viewModel is not { Auth.IsAuthenticated: true, Guide.IsVisible: true })
        {
            GuideSpotlight.HasSpotlight = false;
            GuideSpotlight.SpotlightRect = default;
            return;
        }

        if (!_viewModel.Guide.IsTourPhase || string.IsNullOrWhiteSpace(_viewModel.Guide.ActiveTargetName))
        {
            GuideSpotlight.HasSpotlight = false;
            GuideSpotlight.SpotlightRect = default;
            return;
        }

        var target = this.GetVisualDescendants()
            .OfType<Control>()
            .FirstOrDefault(c => string.Equals(c.Name, _viewModel.Guide.ActiveTargetName, StringComparison.Ordinal)
                && c.IsEffectivelyVisible);

        if (target is null || target.Bounds.Width <= 0 || target.Bounds.Height <= 0)
        {
            GuideSpotlight.HasSpotlight = false;
            GuideSpotlight.SpotlightRect = default;
            PositionStepCard(default, hasTarget: false);
            return;
        }

        var origin = target.TranslatePoint(new Point(0, 0), GuideOverlayRoot);
        if (origin is null)
        {
            GuideSpotlight.HasSpotlight = false;
            GuideSpotlight.SpotlightRect = default;
            PositionStepCard(default, hasTarget: false);
            return;
        }

        var rect = new Rect(origin.Value, target.Bounds.Size);
        GuideSpotlight.SpotlightRect = rect;
        GuideSpotlight.HasSpotlight = true;
        PositionStepCard(rect, hasTarget: true);
    }

    private void PositionStepCard(Rect spot, bool hasTarget)
    {
        var overlayWidth = GuideOverlayRoot.Bounds.Width > 0 ? GuideOverlayRoot.Bounds.Width : Bounds.Width;
        var overlayHeight = GuideOverlayRoot.Bounds.Height > 0 ? GuideOverlayRoot.Bounds.Height : Bounds.Height;
        if (overlayWidth <= 0 || overlayHeight <= 0)
        {
            return;
        }

        var cardWidth = GuideStepCard.Bounds.Width > 0 ? GuideStepCard.Bounds.Width : 390;
        var cardHeight = GuideStepCard.Bounds.Height > 0 ? GuideStepCard.Bounds.Height : 230;
        const double gap = 18;
        const double margin = 20;

        double left;
        double top;

        if (!hasTarget)
        {
            left = (overlayWidth - cardWidth) / 2;
            top = (overlayHeight - cardHeight) / 2;
        }
        else if (spot.Right + gap + cardWidth <= overlayWidth - margin)
        {
            left = spot.Right + gap;
            top = spot.Top + (spot.Height - cardHeight) / 2;
        }
        else if (spot.Left - gap - cardWidth >= margin)
        {
            left = spot.Left - gap - cardWidth;
            top = spot.Top + (spot.Height - cardHeight) / 2;
        }
        else if (spot.Bottom + gap + cardHeight <= overlayHeight - margin)
        {
            left = spot.Left + (spot.Width - cardWidth) / 2;
            top = spot.Bottom + gap;
        }
        else if (spot.Top - gap - cardHeight >= margin)
        {
            left = spot.Left + (spot.Width - cardWidth) / 2;
            top = spot.Top - gap - cardHeight;
        }
        else
        {
            // Geniş içerik vurgulanırken kartı sağ alta yerleştir ki merkez görünür kalsın.
            left = overlayWidth - cardWidth - 36;
            top = overlayHeight - cardHeight - 52;
        }

        left = Math.Clamp(left, margin, Math.Max(margin, overlayWidth - cardWidth - margin));
        top = Math.Clamp(top, margin, Math.Max(margin, overlayHeight - cardHeight - margin));

        Canvas.SetLeft(GuideStepCard, left);
        Canvas.SetTop(GuideStepCard, top);
    }

    private async Task<string?> PickArchiveFileAsync()
    {
        if (StorageProvider is null)
        {
            return null;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Haber Arşivi Seç (CSV veya JSON)",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Haber Arşivi (*.csv, *.json)")
                {
                    Patterns = ["*.csv", "*.json"]
                },
                FilePickerFileTypes.All
            ]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private void OnSidebarStockListTapped(object? sender, TappedEventArgs e)
    {
        if (_viewModel is not null && _viewModel.SelectedPageIndex is 2 or 3 or 5)
        {
            _viewModel.SelectedPageIndex = 0;
        }
    }

    private void OnAuthPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AuthViewModel.IsAuthenticated) && _viewModel is { Auth.IsAuthenticated: false })
        {
            Dispatcher.UIThread.Post(_notifications.CloseAll);
        }
    }

    private void OnAlert(MarketAlert alert)
    {
        if (_viewModel is null || !_viewModel.Auth.IsAuthenticated)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_viewModel is null || !_viewModel.Auth.IsAuthenticated)
            {
                return;
            }

            _notifications.Show(new Notification(
                alert.Title,
                alert.Message,
                alert.IsWarning ? NotificationType.Warning : NotificationType.Information,
                TimeSpan.FromSeconds(8)));
        });
    }
}
