using System.Globalization;
using BorsaTahmin.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.App.ViewModels;

/// <summary>Kayıt olma ve giriş arayüzü (Giriş Yap / Kayıt Ol) durum ve komutlarını yönetir.</summary>
public sealed partial class AuthViewModel : ObservableObject
{
    private const int MinPasswordLength = 6;
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private readonly IAuthService _authService;
    private readonly IUserSettingsStore _settingsStore;
    private readonly ILogger<AuthViewModel> _logger;

    public AuthViewModel(
        IAuthService authService,
        IUserSettingsStore settingsStore,
        ILogger<AuthViewModel> logger)
    {
        _authService = authService;
        _settingsStore = settingsStore;
        _logger = logger;

        var remembered = _settingsStore.Load().RememberedEmail;
        if (!string.IsNullOrWhiteSpace(remembered) && _authService.UserExists(remembered))
        {
            var normalized = remembered.Trim().ToLowerInvariant();
            _currentUserEmail = normalized;
            _currentUserDisplayName = _authService.GetProfile(normalized)?.DisplayName;
            _rememberMe = true;
            _isAuthenticated = true;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IsRegisterMode),
        nameof(HeadingText),
        nameof(SubtitleText),
        nameof(SubmitButtonText),
        nameof(SwitchPromptText),
        nameof(SwitchActionText))]
    private bool _isLoginMode = true;

    public bool IsRegisterMode => !IsLoginMode;

    [ObservableProperty]
    private string _email = "";

    [ObservableProperty]
    private string _password = "";

    [ObservableProperty]
    private string _confirmPassword = "";

    [ObservableProperty]
    private bool _rememberMe;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PasswordMaskChar), nameof(PasswordToggleText))]
    private bool _showPassword;

    public char PasswordMaskChar => ShowPassword ? '\0' : '•';

    public string PasswordToggleText => ShowPassword ? "Gizle" : "Göster";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFeedback))]
    private string? _feedbackMessage;

    [ObservableProperty]
    private bool _isError;

    public bool HasFeedback => !string.IsNullOrWhiteSpace(FeedbackMessage);

    [ObservableProperty]
    private bool _isAuthenticated;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrentUser), nameof(SidebarUserTitle), nameof(AvatarInitials))]
    private string? _currentUserEmail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarUserTitle), nameof(AvatarInitials))]
    private string? _currentUserDisplayName;

    public bool HasCurrentUser => !string.IsNullOrWhiteSpace(CurrentUserEmail);

    public string SidebarUserTitle => !string.IsNullOrWhiteSpace(CurrentUserDisplayName)
        ? CurrentUserDisplayName
        : CurrentUserEmail ?? "";

    public string AvatarInitials => BuildInitials(CurrentUserDisplayName, CurrentUserEmail);

    public string HeadingText => IsLoginMode ? "Tekrar hoş geldiniz" : "Yeni hesap oluşturun";

    public string SubtitleText => IsLoginMode
        ? "Devam etmek için e-posta adresiniz ve şifrenizle giriş yapın."
        : "E-posta adresiniz ve şifrenizle hemen hesap oluşturun.";

    public string SubmitButtonText => IsLoginMode ? "Giriş Yap" : "Kayıt Ol";

    public string SwitchPromptText => IsLoginMode ? "Hesabınız yok mu?" : "Zaten hesabınız var mı?";

    public string SwitchActionText => IsLoginMode ? "Kayıt Ol" : "Giriş Yap";

    public string Disclaimer => "⚠ Bu uygulama akademik amaçlıdır; tahminler yatırım tavsiyesi değildir.";

    public void RefreshDisplayName(string? displayName) =>
        CurrentUserDisplayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim();

    public void SignOutWithMessage(string message)
    {
        IsAuthenticated = false;
        CurrentUserEmail = null;
        CurrentUserDisplayName = null;
        Password = "";
        ConfirmPassword = "";
        RememberMe = false;
        ShowPassword = false;
        IsLoginMode = true;

        SaveRememberedEmail(null);

        IsError = false;
        FeedbackMessage = message;
    }

    internal static string BuildInitials(string? displayName, string? email)
    {
        if (!string.IsNullOrWhiteSpace(displayName))
        {
            var words = displayName.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (words.Length >= 2)
            {
                return $"{char.ToUpper(words[0][0], Turkish)}{char.ToUpper(words[1][0], Turkish)}";
            }

            if (words.Length == 1)
            {
                return words[0].Length >= 2
                    ? words[0][..2].ToUpper(Turkish)
                    : words[0].ToUpper(Turkish);
            }
        }

        if (!string.IsNullOrWhiteSpace(email))
        {
            var local = email.Trim();
            var atIndex = local.IndexOf('@');
            if (atIndex > 0)
            {
                local = local[..atIndex];
            }

            if (local.Length >= 2)
            {
                return local[..2].ToUpper(Turkish);
            }

            if (local.Length == 1)
            {
                return local.ToUpper(Turkish);
            }
        }

        return "BY";
    }

    [RelayCommand]
    private void SelectLoginMode()
    {
        IsLoginMode = true;
        ConfirmPassword = "";
        ClearFeedback();
    }

    [RelayCommand]
    private void SelectRegisterMode()
    {
        IsLoginMode = false;
        ClearFeedback();
    }

    [RelayCommand]
    private void ToggleMode()
    {
        if (IsLoginMode)
        {
            SelectRegisterMode();
        }
        else
        {
            SelectLoginMode();
        }
    }

    [RelayCommand]
    private void ToggleShowPassword() => ShowPassword = !ShowPassword;

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private async Task SubmitAsync(CancellationToken ct = default)
    {
        ClearFeedback();
        IsBusy = true;

        try
        {
            if (IsLoginMode)
            {
                if (string.IsNullOrWhiteSpace(Email))
                {
                    SetError("Lütfen e-posta adresinizi girin.");
                    return;
                }

                if (string.IsNullOrWhiteSpace(Password))
                {
                    SetError("Lütfen şifrenizi girin.");
                    return;
                }

                var result = await _authService.LoginAsync(Email, Password, ct);
                if (!result.Success)
                {
                    SetError(result.ErrorMessage ?? "E-posta adresi veya şifre hatalı.");
                    return;
                }

                CompleteSignIn(result.Email ?? Email.Trim().ToLowerInvariant(), RememberMe);
                _logger.LogInformation("Kullanıcı oturum açtı: {Email}", CurrentUserEmail);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(Email))
                {
                    SetError("Lütfen e-posta adresinizi girin.");
                    return;
                }

                if (string.IsNullOrWhiteSpace(Password) || Password.Length < MinPasswordLength)
                {
                    SetError($"Şifre en az {MinPasswordLength} karakter olmalıdır.");
                    return;
                }

                if (!string.Equals(Password, ConfirmPassword, StringComparison.Ordinal))
                {
                    SetError("Şifreler eşleşmiyor.");
                    return;
                }

                var result = await _authService.RegisterAsync(Email, Password, ct);
                if (!result.Success)
                {
                    SetError(result.ErrorMessage ?? "Kayıt tamamlanamadı.");
                    return;
                }

                CompleteSignIn(result.Email ?? Email.Trim().ToLowerInvariant(), rememberEmail: false);
                _logger.LogInformation("Yeni kullanıcı kaydı tamamlandı: {Email}", CurrentUserEmail);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Logout() => SignOutWithMessage("Oturum kapatıldı.");

    private bool CanSubmit() => !IsBusy;

    private void CompleteSignIn(string email, bool rememberEmail)
    {
        CurrentUserEmail = email;
        CurrentUserDisplayName = _authService.GetProfile(email)?.DisplayName;
        Email = email;
        Password = "";
        ConfirmPassword = "";
        ShowPassword = false;
        SaveRememberedEmail(rememberEmail ? email : null);
        IsAuthenticated = true;
    }

    private void SaveRememberedEmail(string? email)
    {
        var settings = _settingsStore.Load();
        if (string.Equals(settings.RememberedEmail, email, StringComparison.Ordinal))
        {
            return;
        }

        settings.RememberedEmail = email;
        _settingsStore.Save(settings);
    }

    private void SetError(string message)
    {
        IsError = true;
        FeedbackMessage = message;
    }

    private void ClearFeedback()
    {
        IsError = false;
        FeedbackMessage = null;
    }
}
