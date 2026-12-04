using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia;
using FocusPlus.Application.ViewModels;

namespace FocusPlus.Desktop.Views;

public partial class LoginView : UserControl
{
    private readonly LoginViewModel _vm;
    private readonly TextBox _userBox;
    private readonly TextBox _newPassBox;
    private bool _detached;

    public LoginView()
    {
        AvaloniaXamlLoader.Load(this);
        _vm = new LoginViewModel(App.Host, App.Messenger);
        DataContext = _vm;
        _userBox = this.FindControl<TextBox>("UserBox")!;
        _newPassBox = this.FindControl<TextBox>("NewPassBox")!;

        _vm.SignedIn += OnSignedIn;
        _vm.LanguageToggled += OnLanguageToggled;
        _vm.ThemeToggled += OnThemeToggled;
        _vm.PropertyChanged += OnViewModelPropertyChanged;
        App.LanguageChanged += ApplyLanguage;
        App.ThemeChanged += OnThemeChanged;
        Loaded += OnLoaded;
        DetachedFromVisualTree += OnDetached;

        ApplyLanguage();
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        // The window may still be activating; focus after the input pass so the caret lands.
        Dispatcher.UIThread.Post(
            () =>
            {
                if (!_detached)
                {
                    (_vm.RequiresPasswordChange ? _newPassBox : _userBox).Focus();
                }
            },
            DispatcherPriority.Input);
    }

    private void OnSignedIn() => App.SetContent(new ShellView());

    private void OnLanguageToggled()
    {
        App.SetLanguage(!App.IsArabic);
        _vm.RefreshHealth();
    }

    private void OnThemeToggled() => App.ApplyTheme(_vm.IsDark);

    private void OnThemeChanged(bool dark) => Set("ThemeText", dark ? "Dark" : "Light");

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LoginViewModel.RequiresPasswordChange) || !_vm.RequiresPasswordChange)
        {
            return;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                if (!_detached)
                {
                    _newPassBox.Focus();
                }
            },
            DispatcherPriority.Input);
    }

    private void ApplyLanguage()
    {
        FlowDirection = App.Direction;
        Set("BrandTitle", "FocusPlus");
        Set("BrandSub", "BrandSubtitle");
        Set("BrandMission", "AppTitle");
        Set("WelcomeText", "Login");
        Set("WelcomeSub", "BrandSubtitle");
        Set("UserLabel", "Username");
        Set("PassLabel", "Password");
        Set("SignInText", "SignIn");
        Set("LangText", "Language");
        Set("ThemeText", App.IsDark ? "Dark" : "Light");

        Set("ChangeHeader", "PasswordChangeRequired");
        Set("NewPassLabel", "NewPassword");
        Set("ConfirmPassLabel", "ConfirmPassword");
        Set("ChangePasswordText", "ChangePassword");
        SetText("CancelChangeText", $"{Lang.Get("Cancel")} / {Lang.Get("SignOut")}");

        SetAutomationName("NewPassBox", "NewPassword");
        SetAutomationName("ConfirmPassBox", "ConfirmPassword");
        SetAutomationName("ChangePasswordButton", "ChangePassword");
        SetAutomationName("CancelChangeButton", "Cancel");
    }

    private void Set(string control, string key)
    {
        switch (this.FindControl<Control>(control))
        {
            case TextBlock text:
                text.Text = Lang.Get(key);
                break;
            case Button button:
                button.Content = Lang.Get(key);
                break;
        }
    }

    private void SetAutomationName(string control, string key)
    {
        var target = this.FindControl<Control>(control);
        if (target is not null)
        {
            AutomationProperties.SetName(target, Lang.Get(key));
        }
    }

    private void SetText(string control, string value)
    {
        var text = this.FindControl<TextBlock>(control);
        if (text is not null)
        {
            text.Text = value;
        }
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_detached)
        {
            return;
        }

        _detached = true;
        Loaded -= OnLoaded;
        App.LanguageChanged -= ApplyLanguage;
        App.ThemeChanged -= OnThemeChanged;
        _vm.SignedIn -= OnSignedIn;
        _vm.LanguageToggled -= OnLanguageToggled;
        _vm.ThemeToggled -= OnThemeToggled;
        _vm.PropertyChanged -= OnViewModelPropertyChanged;
    }
}
