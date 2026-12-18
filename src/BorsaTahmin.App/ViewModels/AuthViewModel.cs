using System.Globalization;
using Avalonia.Media.Imaging;
using BorsaTahmin.App.Services;
using BorsaTahmin.Core.Options;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.App.ViewModels;

public enum AuthStep
{
    Credentials,
    TwoFactorChallenge,
    TwoFactorSetup,
    TwoFactorComplete,
}

/// <summary>
/// Kayıt, isteğe bağlı veya zorunlu QR eşleştirme, misafir girişi ve 6 haneli Authenticator /
/// tek kullanımlık kurtarma koduyla oturum doğrulama akışlarını yönetir.
/// </summary>
public sealed partial class AuthViewModel : ObservableObject
{
    private const int MinPasswordLength = 6;
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private readonly IAuthService _authService;
    private readonly IUserSettingsStore _settingsStore;
    private readonly ILogger<AuthViewModel> _logger;
    private readonly bool _requireTwoFactor;

    public AuthViewModel(
        IAuthService authService,
        IUserSettingsStore settingsStore,
        ILogger<AuthViewModel> logger,
        IOptions<AppOptions>? options = null)
    {
        _authService = authService;
        _settingsStore = settingsStore;
        _logger = logger;
        _requireTwoFactor = options?.Value.Auth.RequireTwoFactor ?? false;
    }

    public Action<string>? CopyToClipboard { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IsCredentialsStep),
        nameof(IsTwoFactorChallengeStep),
        nameof(IsTwoFactorSetupStep),
        nameof(IsTwoFactorCompleteStep),
        nameof(HeadingText),
        nameof(SubtitleText))]
    private AuthStep _currentStep = AuthStep.Credentials;

    public bool IsCredentialsStep => CurrentStep == AuthStep.Credentials;
    public bool IsTwoFactorChallengeStep => CurrentStep == AuthStep.TwoFactorChallenge;
    public bool IsTwoFactorSetupStep => CurrentStep == AuthStep.TwoFactorSetup;
    public bool IsTwoFactorCompleteStep => CurrentStep == AuthStep.TwoFactorComplete;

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
    private string _pendingEmail = "";

    [ObservableProperty]
    private string _twoFactorCode = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(TwoFactorCodePrompt),
        nameof(TwoFactorCodePlaceholder),
        nameof(ToggleRecoveryCodeText),
        nameof(TwoFactorCodeMaxLength))]
    private bool _useRecoveryCode;

    public string TwoFactorCodePrompt => UseRecoveryCode
        ? "Tek kullanımlık kurtarma kodu"
        : "6 haneli Authenticator kodu";

    public string TwoFactorCodePlaceholder => UseRecoveryCode ? "XXXX-XXXX" : "000000";

    public string ToggleRecoveryCodeText => UseRecoveryCode
        ? "6 haneli Authenticator koduna dön"
        : "Telefonunuza erişemiyor musunuz? Kurtarma kodu kullan";

    public int TwoFactorCodeMaxLength => UseRecoveryCode ? 12 : 7;

    [ObservableProperty]
    private WriteableBitmap? _qrCodeBitmap;

    internal string? PendingSetupSecretBase32 { get; private set; }

    [ObservableProperty]
    private IReadOnlyList<string> _setupRecoveryCodes = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmTwoFactorSetupCommand))]
    [NotifyCanExecuteChangedFor(nameof(VerifyTwoFactorLoginCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFeedback))]
    private string? _feedbackMessage;

    [ObservableProperty]
    private bool _isError;

    public bool HasFeedback => !string.IsNullOrWhiteSpace(FeedbackMessage);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRegisteredSession))]
    private bool _isAuthenticated;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IsRegisteredSession),
        nameof(HasSidebarSession),
        nameof(SidebarUserTitle),
        nameof(SidebarUserSubtitle),
        nameof(AvatarInitials),
        nameof(SidebarAuthActionText))]
    private bool _isGuest;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(HasCurrentUser),
        nameof(HasSidebarSession),
        nameof(IsRegisteredSession),
        nameof(SidebarUserTitle),
        nameof(SidebarUserSubtitle),
        nameof(AvatarInitials))]
    private string? _currentUserEmail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarUserTitle), nameof(AvatarInitials))]
    private string? _currentUserDisplayName;

    public bool RequireTwoFactor => _requireTwoFactor;

    public bool HasCurrentUser => !string.IsNullOrWhiteSpace(CurrentUserEmail);

    public bool HasSidebarSession => HasCurrentUser || IsGuest;

    public bool IsRegisteredSession => IsAuthenticated && !IsGuest && !string.IsNullOrWhiteSpace(CurrentUserEmail);

    public string SidebarUserTitle => IsGuest
        ? "Misafir"
        : !string.IsNullOrWhiteSpace(CurrentUserDisplayName)
            ? CurrentUserDisplayName
            : CurrentUserEmail ?? "";

    public string SidebarUserSubtitle => IsGuest
        ? "Hesap olmadan inceleme"
        : CurrentUserEmail ?? "";

    public string SidebarAuthActionText => IsGuest ? "Giriş Yap" : "Çıkış";

    public string AvatarInitials => IsGuest ? "MS" : BuildInitials(CurrentUserDisplayName, CurrentUserEmail);

    public string HeadingText => CurrentStep switch
    {
        AuthStep.TwoFactorChallenge => "İki Aşamalı Doğrulama",
        AuthStep.TwoFactorSetup => "Authenticator ile Eşleştir",
        AuthStep.TwoFactorComplete => "Kurtarma Kodlarınız Hazır",
        _ => IsLoginMode ? "Tekrar hoş geldiniz" : "Yeni hesap oluşturun",
    };

    public string SubtitleText => CurrentStep switch
    {
        AuthStep.TwoFactorChallenge => $"{PendingEmail} için telefonunuzdaki Authenticator kodunu girin.",
        AuthStep.TwoFactorSetup => "QR kodu Google veya Microsoft Authenticator ile okutup 6 haneli kodu girin.",
        AuthStep.TwoFactorComplete => "Telefonunuzu kaybederseniz yalnızca bu tek kullanımlık kodlarla erişebilirsiniz.",
        _ => IsLoginMode
            ? "Devam etmek için e-posta adresiniz ve şifrenizle giriş yapın."
            : "E-posta adresiniz ve şifrenizle hemen hesap oluşturun.",
    };

    public string SubmitButtonText => IsLoginMode ? "Giriş Yap" : "Kayıt Ol";

    public string SwitchPromptText => IsLoginMode ? "Hesabınız yok mu?" : "Zaten hesabınız var mı?";

    public string SwitchActionText => IsLoginMode ? "Kayıt Ol" : "Giriş Yap";

    public string Disclaimer => "⚠ Bu uygulama akademik amaçlıdır; tahminler yatırım tavsiyesi değildir.";

    public void RefreshDisplayName(string? displayName) =>
        CurrentUserDisplayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim();

    public void SignOutWithMessage(string message)
    {
        IsAuthenticated = false;
        IsGuest = false;
        CurrentUserEmail = null;
        CurrentUserDisplayName = null;
        PendingEmail = "";
        Password = "";
        ConfirmPassword = "";
        TwoFactorCode = "";
        UseRecoveryCode = false;
        RememberMe = false;
        ShowPassword = false;
        IsLoginMode = true;
        CurrentStep = AuthStep.Credentials;

        ReplaceQrBitmap(null);
        SetupRecoveryCodes = [];
        PendingSetupSecretBase32 = null;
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
        CurrentStep = AuthStep.Credentials;
        ConfirmPassword = "";
        ClearFeedback();
    }

    [RelayCommand]
    private void SelectRegisterMode()
    {
        IsLoginMode = false;
        CurrentStep = AuthStep.Credentials;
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
                if (result.RequiresTwoFactor)
                {
                    // Kayıtlı 2FA hesabı: QR gösterilmez, 6 haneli Authenticator veya kurtarma kodu istenir.
                    PendingEmail = result.Email ?? Email.Trim().ToLowerInvariant();
                    Password = "";
                    TwoFactorCode = "";
                    UseRecoveryCode = false;
                    CurrentStep = AuthStep.TwoFactorChallenge;
                    return;
                }

                if (!result.Success)
                {
                    SetError(result.ErrorMessage ?? "E-posta adresi veya şifre hatalı.");
                    return;
                }

                var signedInEmail = result.Email ?? Email.Trim().ToLowerInvariant();
                if (_requireTwoFactor)
                {
                    if (!await TryEnterMandatoryTwoFactorSetupAsync(signedInEmail, ct))
                    {
                        SetError("QR eşleştirme başlatılamadı. Lütfen tekrar deneyin.");
                    }
                }
                else
                {
                    CompleteSignIn(signedInEmail);
                }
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

                var registeredEmail = result.Email ?? Email.Trim().ToLowerInvariant();
                if (_requireTwoFactor)
                {
                    if (!await TryEnterMandatoryTwoFactorSetupAsync(registeredEmail, ct))
                    {
                        SetError("QR eşleştirme başlatılamadı. Lütfen tekrar deneyin.");
                    }
                }
                else
                {
                    CompleteSignIn(registeredEmail);
                }
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private async Task ConfirmTwoFactorSetupAsync(CancellationToken ct = default)
    {
        ClearFeedback();
        if (string.IsNullOrWhiteSpace(PendingEmail))
        {
            SetError("Aktif kurulum oturumu bulunamadı.");
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _authService.ConfirmTwoFactorSetupAsync(PendingEmail, TwoFactorCode, ct);
            if (!result.Success)
            {
                SetError(result.ErrorMessage ?? "6 haneli doğrulama kodu doğrulanamadı.");
                return;
            }

            TwoFactorCode = "";
            ReplaceQrBitmap(null);
            CurrentStep = AuthStep.TwoFactorComplete;
            _logger.LogInformation("2FA ilk kurulumu doğrulandı: {Email}", PendingEmail);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task CancelTwoFactorSetupAsync(CancellationToken ct = default)
    {
        ClearFeedback();
        var email = PendingEmail;
        if (!string.IsNullOrWhiteSpace(email))
        {
            await _authService.CancelTwoFactorSetupAsync(email, ct);
            Email = email;
        }

        PendingEmail = "";
        TwoFactorCode = "";
        PendingSetupSecretBase32 = null;
        SetupRecoveryCodes = [];
        ReplaceQrBitmap(null);
        CurrentStep = AuthStep.Credentials;
    }

    private async Task<bool> TryEnterMandatoryTwoFactorSetupAsync(string email, CancellationToken ct)
    {
        var setup = await _authService.BeginTwoFactorSetupAsync(email, ct);
        if (setup is null)
        {
            return false;
        }

        PendingEmail = setup.Email;
        Password = "";
        ConfirmPassword = "";
        TwoFactorCode = "";
        PendingSetupSecretBase32 = setup.SecretBase32;
        SetupRecoveryCodes = setup.RecoveryCodes;
        ReplaceQrBitmap(QrCodeGenerator.TryRenderToBitmap(setup.OtpAuthUri, pixelsPerModule: 6, quietZoneModules: 3));
        CurrentStep = AuthStep.TwoFactorSetup;
        _logger.LogInformation("İlk kurulum için zorunlu 2FA QR eşleştirme adımı açıldı: {Email}", email);
        return true;
    }

    [RelayCommand]
    private void FinishTwoFactorSetup()
    {
        ClearFeedback();
        var email = PendingEmail;
        SetupRecoveryCodes = [];
        PendingSetupSecretBase32 = null;
        ReplaceQrBitmap(null);
        CompleteSignIn(email);
    }

    [RelayCommand]
    private void CopyRecoveryCodes()
    {
        if (SetupRecoveryCodes.Count == 0)
        {
            return;
        }

        CopyToClipboard?.Invoke(string.Join(Environment.NewLine, SetupRecoveryCodes));
        IsError = false;
        FeedbackMessage = "Kurtarma kodları panoya kopyalandı. Güvenli bir yerde saklayın.";
    }

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private async Task VerifyTwoFactorLoginAsync(CancellationToken ct = default)
    {
        ClearFeedback();
        if (string.IsNullOrWhiteSpace(PendingEmail))
        {
            SetError("Giriş oturumu bulunamadı.");
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _authService.VerifyTwoFactorLoginAsync(PendingEmail, TwoFactorCode, ct);
            if (!result.Success)
            {
                SetError(result.ErrorMessage ?? "Doğrulama kodu geçersiz.");
                return;
            }

            var signedInEmail = result.Email ?? PendingEmail;
            TwoFactorCode = "";
            UseRecoveryCode = false;
            CompleteSignIn(signedInEmail);
            _logger.LogInformation("Kullanıcı 2FA doğrulaması ile oturum açtı: {Email}", CurrentUserEmail);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void ToggleRecoveryCodeMode()
    {
        UseRecoveryCode = !UseRecoveryCode;
        TwoFactorCode = "";
        ClearFeedback();
    }

    [RelayCommand]
    private void CancelTwoFactorChallenge()
    {
        PendingEmail = "";
        TwoFactorCode = "";
        UseRecoveryCode = false;
        CurrentStep = AuthStep.Credentials;
        ClearFeedback();
    }

    [RelayCommand]
    private void ContinueAsGuest()
    {
        ClearFeedback();
        CurrentUserEmail = null;
        CurrentUserDisplayName = null;
        PendingEmail = "";
        Password = "";
        ConfirmPassword = "";
        TwoFactorCode = "";
        UseRecoveryCode = false;
        ShowPassword = false;
        CurrentStep = AuthStep.Credentials;
        ReplaceQrBitmap(null);
        SetupRecoveryCodes = [];
        PendingSetupSecretBase32 = null;

        IsGuest = true;
        IsAuthenticated = true;
        _logger.LogInformation("Kullanıcı misafir oturumu ile giriş yaptı");
    }

    [RelayCommand]
    private void Logout() => SignOutWithMessage(IsGuest ? "Hesap girişi veya kayıt için bilgilerinizi girebilirsiniz." : "Oturum kapatıldı.");

    private bool CanSubmit() => !IsBusy;

    private void CompleteSignIn(string email)
    {
        IsGuest = false;
        CurrentUserEmail = email;
        CurrentUserDisplayName = _authService.GetProfile(email)?.DisplayName;
        PendingEmail = "";
        Email = email;
        Password = "";
        ConfirmPassword = "";
        TwoFactorCode = "";
        UseRecoveryCode = false;
        ShowPassword = false;
        CurrentStep = AuthStep.Credentials;
        ReplaceQrBitmap(null);

        SaveRememberedEmail(null);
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

    private void ReplaceQrBitmap(WriteableBitmap? next)
    {
        var old = QrCodeBitmap;
        QrCodeBitmap = next;
        old?.Dispose();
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
