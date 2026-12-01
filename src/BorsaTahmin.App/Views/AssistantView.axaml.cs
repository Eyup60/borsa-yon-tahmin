using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Threading;
using BorsaTahmin.App.ViewModels;

namespace BorsaTahmin.App.Views;

/// <summary>Yalnızca görünüm işleri: yeni mesaj gelince en alta kaydırır, panel açılınca yazı kutusuna odaklanır.</summary>
public partial class AssistantView : UserControl
{
    private AssistantViewModel? _viewModel;

    public AssistantView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as AssistantViewModel);
    }

    private void Attach(AssistantViewModel? viewModel)
    {
        if (_viewModel is not null)
        {
            _viewModel.Messages.CollectionChanged -= OnMessagesChanged;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = viewModel;
        if (_viewModel is not null)
        {
            _viewModel.Messages.CollectionChanged += OnMessagesChanged;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AssistantViewModel.IsOpen) && _viewModel is { IsOpen: true })
        {
            Dispatcher.UIThread.Post(() => InputBox.Focus(), DispatcherPriority.Background);
        }
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        Dispatcher.UIThread.Post(() => MessagesScroll.ScrollToEnd(), DispatcherPriority.Background);
}
