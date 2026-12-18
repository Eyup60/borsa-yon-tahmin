using System.ComponentModel;
using System.Globalization;
using BorsaTahmin.App.Services;
using BorsaTahmin.Core.Options;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.App.ViewModels;

/// <summary>Giriş yapıldıktan sonra erişilen kullanıcı profil ve hesap yönetimi ekranı.</summary>
public sealed partial class ProfileViewModel : ObservableObject
{
    private const int MinPasswordLength = 6;
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private readonly AuthViewModel _auth;
    private readonly IAuthService _authService;
    private readonly IUserSettingsStore _settingsStore;
    private readonly IPortfolioService? _portfolioService;
    private readonly ILogger<ProfileViewModel> _logger;

    public ProfileViewModel(
        AuthViewModel auth,
        IAuthService authService,
        IUserSettingsStore settingsStore,
        IOptions<AppOptions> options,
        ILogger<ProfileViewModel> logger,
        IPortfolioService? portfolioService = null)
    {
        _auth = auth;
        _authService = authService;
        _settingsStore = settingsStore;
        _portfolioService = portfolioService;
        _logger = logger;

        AvailableSymbols = options.Value.Stocks.Select(s => s.Symbol).ToList();
        UsersFilePathText = Path.Combine(options.Value.ResolveUserDataDirectory(), "users.json");

        _auth.PropertyChanged += OnAuthPropertyChanged;
        if (_auth.IsAuthenticated)
        {
            Load();
        }
    }

    public IReadOnlyList<string> AvailableSymbols { get; }

    public string UsersFilePathText { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderName), nameof(AvatarInitials))]
    private string _email = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderName), nameof(AvatarInitials))]
    private string _displayName = "";

    [ObservableProperty]
    private string _note = "";

    [ObservableProperty]
    private string? _favoriteSymbol;

    [ObservableProperty]
    private bool _rememberMe;

    [ObservableProperty]
    private string _createdAtText = "—";

    [ObservableProperty]
    private string _lastLoginAtText = "—";

    [ObservableProperty]
    private string _currentPassword = "";

    [ObservableProperty]
    private string _newPassword = "";

    [ObservableProperty]
    private string _confirmNewPassword = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PasswordMaskChar), nameof(PasswordToggleText))]
    private bool _showPasswords;

    public char PasswordMaskChar => ShowPasswords ? '\0' : '•';

    public string PasswordToggleText => ShowPasswords ? "Gizle" : "Göster";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProfileFeedback))]
    private string? _profileFeedbackMessage;

    [ObservableProperty]
    private bool _isProfileError;

    public bool HasProfileFeedback => !string.IsNullOrWhiteSpace(ProfileFeedbackMessage);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPasswordFeedback))]
    private string? _passwordFeedbackMessage;

    [ObservableProperty]
    private bool _isPasswordError;

    public bool HasPasswordFeedback => !string.IsNullOrWhiteSpace(PasswordFeedbackMessage);

    [ObservableProperty]
    private bool _isDeleteConfirming;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveProfileCommand))]
    [NotifyCanExecuteChangedFor(nameof(ChangePasswordCommand))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmDeleteAccountCommand))]
    private bool _isBusy;

    public string HeaderName
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(DisplayName))
            {
                return DisplayName.Trim();
            }

            if (!string.IsNullOrWhiteSpace(Email))
            {
                var at = Email.IndexOf('@');
                return at > 0 ? Email[..at] : Email;
            }

            return "Kullanıcı";
        }
    }

    public string AvatarInitials => AuthViewModel.BuildInitials(DisplayName, Email);

    public void Load()
    {
        ClearFeedbacks();
        IsDeleteConfirming = false;
        CurrentPassword = "";
        NewPassword = "";
        ConfirmNewPassword = "";
        ShowPasswords = false;

        var activeEmail = _auth.CurrentUserEmail;
        if (string.IsNullOrWhiteSpace(activeEmail))
        {
            Email = "";
            DisplayName = "";
            Note = "";
            FavoriteSymbol = AvailableSymbols.FirstOrDefault();
            RememberMe = false;
            CreatedAtText = "—";
            LastLoginAtText = "—";
            return;
        }

        Email = activeEmail;
        var profile = _authService.GetProfile(activeEmail);
        var settings = _settingsStore.Load();

        if (profile is not null)
        {
            DisplayName = profile.DisplayName ?? "";
            Note = profile.Note ?? "";
            FavoriteSymbol = !string.IsNullOrWhiteSpace(profile.FavoriteSymbol)
                ? profile.FavoriteSymbol
                : settings.LastSymbol ?? AvailableSymbols.FirstOrDefault();
            CreatedAtText = FormatDate(profile.CreatedAtUtc);
            LastLoginAtText = profile.LastLoginAtUtc is { } last ? FormatDate(last) : "—";
        }
        else
        {
            DisplayName = _auth.CurrentUserDisplayName ?? "";
            Note = "";
            FavoriteSymbol = settings.LastSymbol ?? AvailableSymbols.FirstOrDefault();
            CreatedAtText = "—";
            LastLoginAtText = "—";
        }

        RememberMe = string.Equals(settings.RememberedEmail, activeEmail, StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand(CanExecute = nameof(CanExecuteAction))]
    private async Task SaveProfileAsync(CancellationToken ct = default)
    {
        ClearProfileFeedback();
        if (string.IsNullOrWhiteSpace(Email))
        {
            SetProfileError("Aktif kullanıcı oturumu bulunamadı.");
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _authService.UpdateProfileAsync(Email, DisplayName, Note, FavoriteSymbol, ct);
            if (!result.Success)
            {
                SetProfileError(result.ErrorMessage ?? "Profil bilgileri kaydedilemedi.");
                return;
            }

            _auth.RefreshDisplayName(DisplayName);

            var settings = _settingsStore.Load();
            settings.RememberedEmail = RememberMe ? Email : null;
            if (!string.IsNullOrWhiteSpace(FavoriteSymbol))
            {
                settings.LastSymbol = FavoriteSymbol;
            }

            _settingsStore.Save(settings);

            Load();
            IsProfileError = false;
            ProfileFeedbackMessage = "Profil bilgileriniz kaydedildi.";
            _logger.LogInformation("Profil güncellendi: {Email}", Email);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void ToggleShowPasswords() => ShowPasswords = !ShowPasswords;

    [RelayCommand(CanExecute = nameof(CanExecuteAction))]
    private async Task ChangePasswordAsync(CancellationToken ct = default)
    {
        ClearPasswordFeedback();
        if (string.IsNullOrWhiteSpace(Email))
        {
            SetPasswordError("Aktif kullanıcı oturumu bulunamadı.");
            return;
        }

        if (string.IsNullOrWhiteSpace(CurrentPassword))
        {
            SetPasswordError("Lütfen mevcut şifrenizi girin.");
            return;
        }

        if (string.IsNullOrWhiteSpace(NewPassword) || NewPassword.Length < MinPasswordLength)
        {
            SetPasswordError($"Yeni şifre en az {MinPasswordLength} karakter olmalıdır.");
            return;
        }

        if (!string.Equals(NewPassword, ConfirmNewPassword, StringComparison.Ordinal))
        {
            SetPasswordError("Yeni şifreler eşleşmiyor.");
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _authService.ChangePasswordAsync(Email, CurrentPassword, NewPassword, ct);
            if (!result.Success)
            {
                SetPasswordError(result.ErrorMessage ?? "Şifre güncellenemedi.");
                return;
            }

            CurrentPassword = "";
            NewPassword = "";
            ConfirmNewPassword = "";
            ShowPasswords = false;
            IsPasswordError = false;
            PasswordFeedbackMessage = "Şifreniz başarıyla güncellendi.";
            _logger.LogInformation("Kullanıcı şifresi güncellendi: {Email}", Email);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Logout() => _auth.LogoutCommand.Execute(null);

    [RelayCommand]
    private void RequestDeleteAccount() => IsDeleteConfirming = true;

    [RelayCommand]
    private void CancelDeleteAccount() => IsDeleteConfirming = false;

    [RelayCommand(CanExecute = nameof(CanExecuteAction))]
    private async Task ConfirmDeleteAccountAsync(CancellationToken ct = default)
    {
        ClearProfileFeedback();
        if (string.IsNullOrWhiteSpace(Email))
        {
            return;
        }

        IsBusy = true;
        try
        {
            var deletedEmail = Email;
            var result = await _authService.DeleteAccountAsync(deletedEmail, ct);
            if (!result.Success)
            {
                IsDeleteConfirming = false;
                SetProfileError(result.ErrorMessage ?? "Hesap silinemedi.");
                return;
            }

            if (_portfolioService is not null)
            {
                await _portfolioService.DeletePortfolioAsync(deletedEmail, ct);
            }

            IsDeleteConfirming = false;
            _auth.SignOutWithMessage("Hesabınız silindi.");
            _logger.LogInformation("Kullanıcı hesabı silindi: {Email}", deletedEmail);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanExecuteAction() => !IsBusy;

    private void OnAuthPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AuthViewModel.IsAuthenticated) or nameof(AuthViewModel.CurrentUserEmail))
        {
            Load();
        }
    }

    private static string FormatDate(DateTime utc) =>
        utc == default ? "—" : utc.ToLocalTime().ToString("dd.MM.yyyy HH:mm", Turkish);

    private void SetProfileError(string message)
    {
        IsProfileError = true;
        ProfileFeedbackMessage = message;
    }

    private void SetPasswordError(string message)
    {
        IsPasswordError = true;
        PasswordFeedbackMessage = message;
    }

    private void ClearProfileFeedback()
    {
        IsProfileError = false;
        ProfileFeedbackMessage = null;
    }

    private void ClearPasswordFeedback()
    {
        IsPasswordError = false;
        PasswordFeedbackMessage = null;
    }

    private void ClearFeedbacks()
    {
        ClearProfileFeedback();
        ClearPasswordFeedback();
    }
}
