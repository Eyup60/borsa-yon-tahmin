using System.ComponentModel;
using System.Globalization;
using Avalonia.Media.Imaging;
using BorsaTahmin.App.Services;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Core.Wealth;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.App.ViewModels;

/// <summary>Giriş yapıldıktan sonra erişilen kullanıcı profil, 2FA ve hesap yönetimi ekranı.</summary>
public sealed partial class ProfileViewModel : ObservableObject
{
    private const int MinPasswordLength = 6;
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private readonly AuthViewModel _auth;
    private readonly IAuthService _authService;
    private readonly IUserSettingsStore _settingsStore;
    private readonly IPortfolioService? _portfolioService;
    private readonly IWealthRepository? _wealthRepository;
    private readonly ISecureApiConnectionStore? _apiConnectionStore;
    private readonly ILogger<ProfileViewModel> _logger;

    public ProfileViewModel(
        AuthViewModel auth,
        IAuthService authService,
        IUserSettingsStore settingsStore,
        IOptions<AppOptions> options,
        ILogger<ProfileViewModel> logger,
        IPortfolioService? portfolioService = null,
        IWealthRepository? wealthRepository = null,
        ISecureApiConnectionStore? apiConnectionStore = null)
    {
        _auth = auth;
        _authService = authService;
        _settingsStore = settingsStore;
        _portfolioService = portfolioService;
        _wealthRepository = wealthRepository;
        _apiConnectionStore = apiConnectionStore;
        _logger = logger;

        AvailableSymbols = options.Value.Stocks.Select(s => s.Symbol).ToList();
        UsersFilePathText = Path.Combine(options.Value.ResolveUserDataDirectory(), "users.json");

        _auth.PropertyChanged += OnAuthPropertyChanged;
        if (_auth.IsAuthenticated)
        {
            Load();
        }
    }

    public Action<string>? CopyToClipboard { get; set; }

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
    private string _passwordChangeTotpCode = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PasswordMaskChar), nameof(PasswordToggleText))]
    private bool _showPasswords;

    public char PasswordMaskChar => ShowPasswords ? '\0' : '•';

    public string PasswordToggleText => ShowPasswords ? "Gizle" : "Göster";

    // ─── 2FA Güvenlik Durumu ───

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(TwoFactorStatusBadgeText),
        nameof(CanStartTwoFactorSetup))]
    private bool _isTwoFactorEnabled;

    public string TwoFactorStatusBadgeText => IsTwoFactorEnabled ? "2FA Etkin" : "2FA Kapalı";

    [ObservableProperty]
    private string _twoFactorEnabledAtText = "—";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecoveryCodesCountText))]
    private int _remainingRecoveryCodes;

    public string RecoveryCodesCountText => $"{RemainingRecoveryCodes} tek kullanımlık kurtarma kodu kaldı";

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(StartTwoFactorSetupText),
        nameof(CanStartTwoFactorSetup))]
    private bool _isStartingTwoFactorSetup;

    public bool CanStartTwoFactorSetup => !IsTwoFactorEnabled && !IsStartingTwoFactorSetup;

    public string StartTwoFactorSetupText => "2FA Kurulumunu Başlat (QR)";

    [ObservableProperty]
    private WriteableBitmap? _setupQrCodeBitmap;

    internal string? PendingSetupSecretBase32 { get; private set; }

    [ObservableProperty]
    private string _setupVerificationCode = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLatestRecoveryCodes))]
    private IReadOnlyList<string> _latestRecoveryCodes = [];

    public bool HasLatestRecoveryCodes => LatestRecoveryCodes.Count > 0;

    [ObservableProperty]
    private bool _isDisablingTwoFactor;

    [ObservableProperty]
    private string _disableTwoFactorPassword = "";

    [ObservableProperty]
    private string _disableTwoFactorCode = "";

    [ObservableProperty]
    private bool _isRegeneratingRecoveryCodes;

    [ObservableProperty]
    private string _regeneratePassword = "";

    [ObservableProperty]
    private string _regenerateTotpCode = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTwoFactorFeedback))]
    private string? _twoFactorFeedbackMessage;

    [ObservableProperty]
    private bool _isTwoFactorError;

    public bool HasTwoFactorFeedback => !string.IsNullOrWhiteSpace(TwoFactorFeedbackMessage);

    // ─── Geri Bildirim & İşlem Durumu ───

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
    [NotifyCanExecuteChangedFor(nameof(BeginTwoFactorSetupCommand))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmTwoFactorSetupCommand))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmDisableTwoFactorCommand))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmRegenerateRecoveryCodesCommand))]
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
        PasswordChangeTotpCode = "";
        ShowPasswords = false;

        IsStartingTwoFactorSetup = false;
        ReplaceSetupQrBitmap(null);
        PendingSetupSecretBase32 = null;
        SetupVerificationCode = "";
        LatestRecoveryCodes = [];
        IsDisablingTwoFactor = false;
        DisableTwoFactorPassword = "";
        DisableTwoFactorCode = "";
        IsRegeneratingRecoveryCodes = false;
        RegeneratePassword = "";
        RegenerateTotpCode = "";

        var activeEmail = _auth.CurrentUserEmail;
        if (string.IsNullOrWhiteSpace(activeEmail))
        {
            Email = "";
            DisplayName = "";
            Note = "";
            FavoriteSymbol = AvailableSymbols.FirstOrDefault();
            CreatedAtText = "—";
            LastLoginAtText = "—";
            IsTwoFactorEnabled = false;
            TwoFactorEnabledAtText = "—";
            RemainingRecoveryCodes = 0;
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

        RefreshSecurityStatus();
    }

    private void RefreshSecurityStatus()
    {
        if (string.IsNullOrWhiteSpace(Email))
        {
            IsTwoFactorEnabled = false;
            TwoFactorEnabledAtText = "—";
            RemainingRecoveryCodes = 0;
            return;
        }

        var status = _authService.GetTwoFactorStatus(Email);
        IsTwoFactorEnabled = status.IsEnabled;
        TwoFactorEnabledAtText = status.EnabledAtUtc is { } dt ? FormatDate(dt) : "—";
        RemainingRecoveryCodes = status.RemainingRecoveryCodes;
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
            settings.RememberedEmail = null;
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

        if (IsTwoFactorEnabled && string.IsNullOrWhiteSpace(PasswordChangeTotpCode))
        {
            SetPasswordError("2FA etkin hesapta şifre değiştirmek için 6 haneli Authenticator kodunu girin.");
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _authService.ChangePasswordAsync(
                Email,
                CurrentPassword,
                NewPassword,
                IsTwoFactorEnabled ? PasswordChangeTotpCode : null,
                ct);
            if (!result.Success)
            {
                SetPasswordError(result.ErrorMessage ?? "Şifre güncellenemedi.");
                return;
            }

            RefreshSecurityStatus();
            CurrentPassword = "";
            NewPassword = "";
            ConfirmNewPassword = "";
            PasswordChangeTotpCode = "";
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

    // ─── 2FA Yönetimi Komutları ───

    [RelayCommand(CanExecute = nameof(CanExecuteAction))]
    private async Task BeginTwoFactorSetupAsync(CancellationToken ct = default)
    {
        ClearTwoFactorFeedback();
        if (string.IsNullOrWhiteSpace(Email))
        {
            SetTwoFactorError("Aktif kullanıcı oturumu bulunamadı.");
            return;
        }

        IsBusy = true;
        try
        {
            var setup = await _authService.BeginTwoFactorSetupAsync(Email, ct);
            if (setup is null)
            {
                SetTwoFactorError("2FA kurulumu başlatılamadı.");
                return;
            }

            PendingSetupSecretBase32 = setup.SecretBase32;
            LatestRecoveryCodes = setup.RecoveryCodes;
            SetupVerificationCode = "";
            ReplaceSetupQrBitmap(QrCodeGenerator.TryRenderToBitmap(setup.OtpAuthUri, pixelsPerModule: 6, quietZoneModules: 3));
            IsStartingTwoFactorSetup = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExecuteAction))]
    private async Task ConfirmTwoFactorSetupAsync(CancellationToken ct = default)
    {
        ClearTwoFactorFeedback();
        if (string.IsNullOrWhiteSpace(Email))
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _authService.ConfirmTwoFactorSetupAsync(Email, SetupVerificationCode, ct);
            if (!result.Success)
            {
                SetTwoFactorError(result.ErrorMessage ?? "6 haneli kod doğrulanamadı.");
                return;
            }

            IsStartingTwoFactorSetup = false;
            SetupVerificationCode = "";
            PendingSetupSecretBase32 = null;
            ReplaceSetupQrBitmap(null);

            var settings = _settingsStore.Load();
            if (settings.RememberedEmail is not null)
            {
                settings.RememberedEmail = null;
                _settingsStore.Save(settings);
            }

            RefreshSecurityStatus();
            IsTwoFactorError = false;
            TwoFactorFeedbackMessage = "İki aşamalı doğrulama (2FA) etkinleştirildi. Kurtarma kodlarınızı güvenli bir yere kaydedin.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task CancelTwoFactorSetupAsync(CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(Email))
        {
            await _authService.CancelTwoFactorSetupAsync(Email, ct);
        }

        IsStartingTwoFactorSetup = false;
        SetupVerificationCode = "";
        PendingSetupSecretBase32 = null;
        LatestRecoveryCodes = [];
        ReplaceSetupQrBitmap(null);
        ClearTwoFactorFeedback();
    }

    [RelayCommand]
    private void RequestDisableTwoFactor()
    {
        ClearTwoFactorFeedback();
        IsRegeneratingRecoveryCodes = false;
        DisableTwoFactorPassword = "";
        DisableTwoFactorCode = "";
        IsDisablingTwoFactor = true;
    }

    [RelayCommand]
    private void CancelDisableTwoFactor()
    {
        IsDisablingTwoFactor = false;
        DisableTwoFactorPassword = "";
        DisableTwoFactorCode = "";
        ClearTwoFactorFeedback();
    }

    [RelayCommand(CanExecute = nameof(CanExecuteAction))]
    private async Task ConfirmDisableTwoFactorAsync(CancellationToken ct = default)
    {
        ClearTwoFactorFeedback();
        if (string.IsNullOrWhiteSpace(Email))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(DisableTwoFactorPassword))
        {
            SetTwoFactorError("2FA'yı kapatmak için mevcut şifrenizi girin.");
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _authService.DisableTwoFactorAsync(
                Email,
                DisableTwoFactorPassword,
                DisableTwoFactorCode,
                ct);
            if (!result.Success)
            {
                SetTwoFactorError(result.ErrorMessage ?? "2FA devre dışı bırakılamadı.");
                return;
            }

            IsDisablingTwoFactor = false;
            DisableTwoFactorPassword = "";
            DisableTwoFactorCode = "";
            LatestRecoveryCodes = [];
            RefreshSecurityStatus();

            IsTwoFactorError = false;
            TwoFactorFeedbackMessage = "İki aşamalı doğrulama kapatıldı.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void RequestRegenerateRecoveryCodes()
    {
        ClearTwoFactorFeedback();
        IsDisablingTwoFactor = false;
        RegeneratePassword = "";
        RegenerateTotpCode = "";
        IsRegeneratingRecoveryCodes = true;
    }

    [RelayCommand]
    private void CancelRegenerateRecoveryCodes()
    {
        IsRegeneratingRecoveryCodes = false;
        RegeneratePassword = "";
        RegenerateTotpCode = "";
        ClearTwoFactorFeedback();
    }

    [RelayCommand(CanExecute = nameof(CanExecuteAction))]
    private async Task ConfirmRegenerateRecoveryCodesAsync(CancellationToken ct = default)
    {
        ClearTwoFactorFeedback();
        if (string.IsNullOrWhiteSpace(Email))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(RegeneratePassword))
        {
            SetTwoFactorError("Kurtarma kodlarını yenilemek için şifrenizi girin.");
            return;
        }

        IsBusy = true;
        try
        {
            var regen = await _authService.RegenerateRecoveryCodesAsync(
                Email,
                RegeneratePassword,
                RegenerateTotpCode,
                ct);
            if (!regen.Success)
            {
                SetTwoFactorError(regen.ErrorMessage ?? "Kurtarma kodları yenilenemedi.");
                return;
            }

            LatestRecoveryCodes = regen.RecoveryCodes;
            IsRegeneratingRecoveryCodes = false;
            RegeneratePassword = "";
            RegenerateTotpCode = "";
            RefreshSecurityStatus();

            IsTwoFactorError = false;
            TwoFactorFeedbackMessage = "Yeni tek kullanımlık kurtarma kodları oluşturuldu. Eskileri artık geçersizdir.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void CopyProfileRecoveryCodes()
    {
        if (LatestRecoveryCodes.Count == 0)
        {
            return;
        }

        CopyToClipboard?.Invoke(string.Join(Environment.NewLine, LatestRecoveryCodes));
        IsTwoFactorError = false;
        TwoFactorFeedbackMessage = "Kurtarma kodları panoya kopyalandı.";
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

            if (_wealthRepository is not null)
            {
                await _wealthRepository.DeleteUserDataAsync(deletedEmail, ct);
            }

            if (_apiConnectionStore is not null)
            {
                await _apiConnectionStore.DeleteUserConnectionsAsync(deletedEmail, ct);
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

    private void ReplaceSetupQrBitmap(WriteableBitmap? next)
    {
        var old = SetupQrCodeBitmap;
        SetupQrCodeBitmap = next;
        old?.Dispose();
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

    private void SetTwoFactorError(string message)
    {
        IsTwoFactorError = true;
        TwoFactorFeedbackMessage = message;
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

    private void ClearTwoFactorFeedback()
    {
        IsTwoFactorError = false;
        TwoFactorFeedbackMessage = null;
    }

    private void ClearFeedbacks()
    {
        ClearProfileFeedback();
        ClearPasswordFeedback();
        ClearTwoFactorFeedback();
    }
}
