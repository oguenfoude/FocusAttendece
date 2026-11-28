using FocusPlus.Application.Mvvm;
using FocusPlus.Domain.Entities;

namespace FocusPlus.Application.ViewModels;

public sealed class LoginViewModel : ObservableObject
{
    private readonly AppHost _host;
    private readonly IUiMessenger? _ui;
    private string _username = DefaultUsername;
    private string _password = string.Empty;
    private string? _errorText;
    private bool _isBusy;
    private bool _databaseHealthy;
    private string _databaseStatus = string.Empty;
    private bool _rememberUsername;
    private bool _isDark;
    private bool _requiresPasswordChange;
    private string _newPassword = string.Empty;
    private string _confirmPassword = string.Empty;
    // The password that just authenticated this operator; the forced change verifies it again.
    private string _currentPassword = string.Empty;

    private const string DefaultUsername = "admin";
    private const string RememberKey = "auth.rememberUsername";
    private const string LastUserKey = "auth.lastUsername";
    private const string ThemeKey = "ui.theme";
    private const int MinimumPasswordLength = 8;

    public LoginViewModel(AppHost host, IUiMessenger? ui = null)
    {
        _host = host;
        _ui = ui;
        LoginCommand = new AsyncRelayCommand(LoginAsync, () => !IsBusy && IsLoginFormVisible);
        ChangePasswordCommand = new AsyncRelayCommand(ChangePasswordAsync, () => !IsBusy && RequiresPasswordChange);
        CancelPasswordChangeCommand = new RelayCommand(CancelPasswordChange, () => RequiresPasswordChange);
        ToggleLanguageCommand = new RelayCommand(ToggleLanguage);
        ToggleThemeCommand = new RelayCommand(ToggleTheme);
        RefreshHealth();

        _rememberUsername = host.Preferences.Get(RememberKey) == "1";
        if (_rememberUsername && host.Preferences.Get(LastUserKey) is { Length: > 0 } saved)
        {
            _username = saved;
        }

        _isDark = string.Equals(host.Preferences.Get(ThemeKey), "Dark", StringComparison.OrdinalIgnoreCase);
    }

    public AsyncRelayCommand LoginCommand { get; }

    public AsyncRelayCommand ChangePasswordCommand { get; }

    public RelayCommand CancelPasswordChangeCommand { get; }

    public RelayCommand ToggleLanguageCommand { get; }

    public RelayCommand ToggleThemeCommand { get; }

    public bool RememberUsername
    {
        get => _rememberUsername;
        set => SetProperty(ref _rememberUsername, value);
    }

    public bool IsDark
    {
        get => _isDark;
        private set => SetProperty(ref _isDark, value);
    }

    public string ThemeLabel => IsDark ? (IsArabic ? "داكن" : "Sombre") : (IsArabic ? "فاتح" : "Clair");

    public string BrandBranch
    {
        get
        {
            var sites = _host.Organization.GetSites();
            var site = sites.Count > 0 ? sites[0] : null;
            if (site is null)
            {
                return IsArabic ? "ديوان الترقية والتسيير العقاري — ولاية المسيلة" : "OPGI — Direction Générale de M'Sila";
            }

            return IsArabic ? site.NameAr : site.NameFr;
        }
    }

    public string Username
    {
        get => _username;
        set => SetProperty(ref _username, value);
    }

    public string Password
    {
        get => _password;
        set => SetProperty(ref _password, value);
    }

    /// <summary>True when the authenticated operator must replace the seeded password before the shell opens.</summary>
    public bool RequiresPasswordChange
    {
        get => _requiresPasswordChange;
        private set
        {
            if (SetProperty(ref _requiresPasswordChange, value))
            {
                OnPropertyChanged(nameof(IsLoginFormVisible));
                LoginCommand.RaiseCanExecuteChanged();
                ChangePasswordCommand.RaiseCanExecuteChanged();
                CancelPasswordChangeCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Inverse of <see cref="RequiresPasswordChange"/>; avoids a value converter in the view.</summary>
    public bool IsLoginFormVisible => !RequiresPasswordChange;

    public string NewPassword
    {
        get => _newPassword;
        set => SetProperty(ref _newPassword, value);
    }

    public string ConfirmPassword
    {
        get => _confirmPassword;
        set => SetProperty(ref _confirmPassword, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                LoginCommand.RaiseCanExecuteChanged();
                ChangePasswordCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string? ErrorText
    {
        get => _errorText;
        private set => SetProperty(ref _errorText, value);
    }

    public bool DatabaseHealthy
    {
        get => _databaseHealthy;
        private set => SetProperty(ref _databaseHealthy, value);
    }

    public string DatabaseStatus
    {
        get => _databaseStatus;
        private set => SetProperty(ref _databaseStatus, value);
    }

    public bool IsArabic => _host.Session.IsArabic;

    public string LanguageLabel => IsArabic ? "Français" : "العربية";

    public event Action? SignedIn;

    public event Action? LanguageToggled;

    public event Action? ThemeToggled;

    private void ToggleTheme()
    {
        IsDark = !IsDark;
        _host.Settings.SetTheme(IsDark ? "Dark" : "Light");
        OnPropertyChanged(nameof(ThemeLabel));
        ThemeToggled?.Invoke();
    }

    public void RefreshHealth()
    {
        DatabaseHealthy = _host.Db.IsHealthy(out var message);
        DatabaseStatus = DatabaseHealthy
            ? (IsArabic ? "قاعدة البيانات SQLite جاهزة (WAL)" : "Base SQLite prête (WAL)")
            : message;
        OnPropertyChanged(nameof(IsArabic), nameof(LanguageLabel));
    }

    public void ToggleLanguage()
    {
        _host.Session.IsArabic = !_host.Session.IsArabic;
        _host.Settings.SetLanguage(_host.Session.IsArabic ? "ar" : "fr");
        ErrorText = null;
        OnPropertyChanged(nameof(IsArabic), nameof(LanguageLabel), nameof(BrandBranch), nameof(ThemeLabel));
        RefreshHealth();
        LanguageToggled?.Invoke();
    }

    private async Task LoginAsync()
    {
        if (RequiresPasswordChange)
        {
            return;
        }

        ErrorText = null;
        if (string.IsNullOrWhiteSpace(Username) || string.IsNullOrWhiteSpace(Password))
        {
            ErrorText = Labels.Error(ErrorCodes.Required, IsArabic);
            return;
        }

        IsBusy = true;
        try
        {
            var result = await Task.Run(() => _host.Auth.Login(Username.Trim(), Password)).ConfigureAwait(true);
            if (!result.Success || result.User is null)
            {
                ErrorText = Labels.Error(result.Error, IsArabic);
                return;
            }

            _host.Session.SignIn(result.User);
            _host.Preferences.Set(RememberKey, RememberUsername ? "1" : "0");
            _host.Preferences.Set(LastUserKey, RememberUsername ? Username.Trim() : string.Empty);

            if (_host.Session.MustChangePassword)
            {
                // Keep the verified password in memory only until the forced change succeeds.
                _currentPassword = Password;
                Password = string.Empty;
                ErrorText = null;
                RequiresPasswordChange = true;
                return;
            }

            _currentPassword = string.Empty;
            Password = string.Empty;
            SignedIn?.Invoke();
        }
        catch (Exception ex)
        {
            _host.Logger.Error("Login failed unexpectedly.", ex);
            ErrorText = Labels.Error(null, IsArabic);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ChangePasswordAsync()
    {
        if (!RequiresPasswordChange || IsBusy)
        {
            return;
        }

        ErrorText = null;
        if (string.IsNullOrWhiteSpace(NewPassword))
        {
            Fail(Labels.Error(ErrorCodes.Required, IsArabic));
            return;
        }

        if (NewPassword.Length < MinimumPasswordLength)
        {
            Fail(Labels.Error(ErrorCodes.PasswordTooShort, IsArabic));
            return;
        }

        if (!string.Equals(NewPassword, ConfirmPassword, StringComparison.Ordinal))
        {
            Fail(IsArabic ? "كلمتا المرور غير متطابقتين." : "Les deux mots de passe ne correspondent pas.");
            return;
        }

        if (_host.Session.User is not { } user || string.IsNullOrEmpty(_currentPassword))
        {
            Fail(Labels.Error(null, IsArabic));
            return;
        }

        IsBusy = true;
        try
        {
            var result = await Task.Run(() => _host.Auth.ChangePassword(user, _currentPassword, NewPassword))
                .ConfigureAwait(true);
            if (!result.Success)
            {
                Fail(Labels.Error(result.ErrorCode, IsArabic));
                return;
            }

            _host.Session.MarkPasswordChanged();
            _currentPassword = string.Empty;
            NewPassword = string.Empty;
            ConfirmPassword = string.Empty;
            Password = string.Empty;
            RequiresPasswordChange = false;
            SignedIn?.Invoke();
            // Notify after navigation so the shell's snackbar channel is already subscribed.
            _ui?.Notify(
                IsArabic ? "تم تغيير كلمة المرور." : "Mot de passe modifié.",
                UiSeverity.Success);
        }
        catch (Exception ex)
        {
            _host.Logger.Error("Password change failed unexpectedly.", ex);
            Fail(Labels.Error(null, IsArabic));
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Fail(string message)
    {
        ErrorText = message;
        _ui?.Notify(message, UiSeverity.Error);
    }

    /// <summary>Abandons the forced change and returns to the credential form.</summary>
    public void CancelPasswordChange()
    {
        if (!RequiresPasswordChange)
        {
            return;
        }

        _host.Session.SignOut();
        _currentPassword = string.Empty;
        NewPassword = string.Empty;
        ConfirmPassword = string.Empty;
        Password = string.Empty;
        ErrorText = null;
        RequiresPasswordChange = false;
    }
}
