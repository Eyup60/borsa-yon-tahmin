using Avalonia.Controls;
using Avalonia.Input.Platform;
using BorsaTahmin.App.ViewModels;

namespace BorsaTahmin.App.Views;

public partial class AuthView : UserControl
{
    private AuthViewModel? _viewModel;

    public AuthView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as AuthViewModel);
    }

    private void Attach(AuthViewModel? viewModel)
    {
        if (_viewModel is not null && ReferenceEquals(_viewModel.CopyToClipboard, (Action<string>)CopyText))
        {
            _viewModel.CopyToClipboard = null;
        }

        _viewModel = viewModel;
        if (_viewModel is not null)
        {
            _viewModel.CopyToClipboard = CopyText;
        }
    }

    private void CopyText(string text)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            _ = clipboard.SetTextAsync(text);
        }
    }
}
