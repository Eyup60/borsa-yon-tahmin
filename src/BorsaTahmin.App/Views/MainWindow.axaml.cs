using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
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
    }

    private void Attach(MainWindowViewModel? viewModel)
    {
        if (_viewModel is not null)
        {
            _viewModel.Alerts.AlertRaised -= OnAlert;
            _viewModel.DataSources.PickArchiveFileAsync = null;
        }

        _viewModel = viewModel;
        if (_viewModel is not null)
        {
            _viewModel.Alerts.AlertRaised += OnAlert;
            _viewModel.DataSources.PickArchiveFileAsync = PickArchiveFileAsync;
        }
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

    private void OnAlert(MarketAlert alert) => Dispatcher.UIThread.Post(() => _notifications.Show(new Notification(
        alert.Title,
        alert.Message,
        alert.IsWarning ? NotificationType.Warning : NotificationType.Information,
        TimeSpan.FromSeconds(8))));
}
