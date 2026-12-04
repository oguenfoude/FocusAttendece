using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using FocusPlus.Application;
using FocusPlus.Application.ViewModels;

namespace FocusPlus.Desktop.Views;

public partial class SitesView : UserControl
{
    private readonly SiteConsolidationViewModel _vm;
    private readonly Button _importButton;
    private bool _exporting;
    private bool _importing;
    private bool _detached;

    public SitesView()
    {
        AvaloniaXamlLoader.Load(this);
        _vm = new SiteConsolidationViewModel(App.Host, App.Messenger);
        DataContext = _vm;

        _importButton = this.FindControl<Button>("ImportPackageButton")!;

        _vm.ExportRequested += OnExportRequested;
        App.LanguageChanged += ApplyLanguage;
        DetachedFromVisualTree += OnDetached;

        ApplyLanguage();
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            await _vm.RefreshAsync();
        }
        catch (Exception ex)
        {
            App.Host.Logger.Error("Sites workspace load failed.", ex);
            App.Messenger.Notify(Lang.Get("ErrorLoad"), UiSeverity.Error);
        }
    }

    private async void OnExportRequested() => await ExportAsync();

    private async Task ExportAsync()
    {
        if (_exporting || _vm.IsBusy)
        {
            return;
        }

        _exporting = true;
        try
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.StorageProvider is null)
            {
                App.Messenger.Notify(Lang.Get("ErrorExport"), UiSeverity.Error);
                return;
            }

            var site = _vm.Sites.FirstOrDefault(
                row => string.Equals(row.Id, _vm.SelectedExportSiteId, StringComparison.Ordinal));
            var code = string.IsNullOrWhiteSpace(site?.Code) ? "site" : site!.Code;
            var suggested = string.Create(
                CultureInfo.InvariantCulture,
                $"{code}-{DateTime.Now:yyyyMMdd}.fpcpkg");

            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Lang.Get("ExportPackage"),
                SuggestedFileName = suggested,
                DefaultExtension = "fpcpkg",
                ShowOverwritePrompt = true,
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("FPCPKG")
                    {
                        Patterns = new[] { "*.fpcpkg" }
                    }
                }
            });

            if (file is null)
            {
                return;
            }

            var path = file.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path))
            {
                App.Messenger.Notify(Lang.Get("ErrorExport"), UiSeverity.Error);
                return;
            }

            var result = _vm.ExportPackage(path);
            if (result.Success)
            {
                App.Messenger.Notify(
                    $"{Lang.Get("ExportSaved")}: {Path.GetFileName(path)}",
                    UiSeverity.Success);
            }
        }
        catch (Exception ex)
        {
            App.Host.Logger.Error("Package export failed.", ex);
            App.Messenger.Notify(Lang.Get("ErrorExport"), UiSeverity.Error);
        }
        finally
        {
            _exporting = false;
        }
    }

    private async void ImportPackage_Click(object? sender, RoutedEventArgs e)
    {
        if (_importing || _vm.IsBusy)
        {
            return;
        }

        try
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.StorageProvider is null)
            {
                App.Messenger.Notify(Lang.Get("ErrorLoad"), UiSeverity.Error);
                return;
            }

            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Lang.Get("ImportPackage"),
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("FPCPKG")
                    {
                        Patterns = new[] { "*.fpcpkg" }
                    }
                }
            });

            if (files.Count == 0)
            {
                return;
            }

            var path = files[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path))
            {
                App.Messenger.Notify(Lang.Get("ErrorGeneric"), UiSeverity.Error);
                return;
            }

            _importing = true;
            _importButton.IsEnabled = false;
            _vm.InspectPackage(path);
        }
        catch (Exception ex)
        {
            App.Host.Logger.Error("Package inspection failed.", ex);
            App.Messenger.Notify(Lang.Get("ErrorGeneric"), UiSeverity.Error);
        }
        finally
        {
            _importing = false;
            _importButton.IsEnabled = _vm.CanImportHere;
        }
    }

    private void ApplyLanguage()
    {
        FlowDirection = App.Direction;

        Set("PageTitleText", "Sites");
        Set("PageSubtitleText", "SitesSubtitle");
        Set("RefreshPageButton", "Refresh");
        Set("RetryButton", "Retry");
        Set("SitesTitle", "Sites");
        Set("AddSiteButton", "AddSite");
        Set("CodeColumn", "SiteCode");
        Set("NameColumn", "Site");
        Set("TypeColumn", "SiteType");
        Set("LocationColumn", "City");
        Set("AddressColumn", null, App.IsArabic ? "العنوان" : "Adresse");

        Set("SiteEditorTitle", "Site");
        Set("SiteCodeLabel", "SiteCode");
        Set("SiteNameArLabel", "SiteNameAr");
        Set("SiteNameFrLabel", "SiteNameFr");
        Set("CountryCodeLabel", "CountryCode");
        Set("CityLabel", "City");
        Set("WilayaCodeLabel", "WilayaCode");
        Set("SiteTypeLabel", "SiteType");
        Set("ParentSiteLabel", "ParentSite");
        Set("AddressLabel", null, App.IsArabic ? "العنوان" : "Adresse");
        Set("SaveSiteButton", "Save");
        Set("CancelSiteButton", "Cancel");
        Set("SiteTypeMainItem", "MainSite");
        Set("SiteTypeBranchItem", "Branch");

        Set("ExportTitle", "Consolidation");
        Set("ExportSubtitle", "ConsolidationSubtitle");
        Set("ExportSiteLabel", "Site");
        Set("ExportFromLabel", "From");
        Set("ExportToLabel", "To");
        Set("ExportPassphraseLabel", "Passphrase");
        Set("ExportConfirmLabel", "ConfirmPassphrase");
        Set("PassphraseHintText", "PassphraseHint");
        Set("ExportPackageButton", "ExportPackage");

        Set("ImportTitle", "ImportPackage");
        Set("ImportPackageButton", "ImportPackage");
        Set("ImportPassphraseLabel", "Passphrase");
        Set("PreviewTitle", "PackagePreview");
        Set("PreviewSourceLabel", "PackageSource");
        Set("PreviewCreatedLabel", "PackageCreated");
        Set("PreviewPackageIdLabel", "PackageIdLabel");
        Set("ConflictsLabel", "Conflicts");
        Set("CommitImportButton", "CommitImport");
        Set("CancelImportButton", "Cancel");

        Set("HistoryTitle", "ImportHistory");
        Set("RefreshHistoryButton", "Refresh");
        Set("ImportedAtColumn", "ImportedAt");
        Set("SourceColumn", "PackageSource");
        Set("ImportedByColumn", "ImportedBy");
        Set("PackageColumn", "PackageIdLabel");
        Set("LoadingText", "Loading");
        Set("EmptySitesTitle", null, App.IsArabic ? "لا توجد مواقع بعد" : "Aucun site enregistré");
        Set("EmptySitesHint", null, App.IsArabic
            ? "أضف موقعاً جديداً للبدء."
            : "Ajoutez un site pour commencer.");
        Set("EmptyHistoryText", null, App.IsArabic
            ? "لم تُستورد أي حزمة بعد."
            : "Aucun paquet importé pour le moment.");

        var importButton = this.FindControl<Button>("ImportPackageButton");
        if (importButton is not null)
        {
            ToolTip.SetTip(importButton, Lang.Get("ChooseFile"));
        }

        var codeBox = this.FindControl<TextBox>("SiteCodeBox");
        if (codeBox is not null)
        {
            codeBox.Watermark = Lang.Get("SiteCode");
        }

        var countryBox = this.FindControl<TextBox>("CountryCodeBox");
        if (countryBox is not null)
        {
            countryBox.Watermark = Lang.Get("CountryCode");
        }

        var cityBox = this.FindControl<TextBox>("CityBox");
        if (cityBox is not null)
        {
            cityBox.Watermark = Lang.Get("City");
        }

        var wilayaBox = this.FindControl<TextBox>("WilayaCodeBox");
        if (wilayaBox is not null)
        {
            wilayaBox.Watermark = Lang.Get("Wilaya");
        }

        var parentBox = this.FindControl<ComboBox>("ParentSiteBox");
        if (parentBox is not null)
        {
            parentBox.PlaceholderText = Lang.Get("ParentSite");
        }

        var exportSiteBox = this.FindControl<ComboBox>("ExportSiteBox");
        if (exportSiteBox is not null)
        {
            exportSiteBox.PlaceholderText = Lang.Get("Site");
        }

        SetAutomationName("SiteCodeBox", "SiteCode");
        SetAutomationName("SiteNameArBox", "SiteNameAr");
        SetAutomationName("SiteNameFrBox", "SiteNameFr");
        SetAutomationName("CountryCodeBox", "CountryCode");
        SetAutomationName("CityBox", "City");
        SetAutomationName("WilayaCodeBox", "WilayaCode");
        SetAutomationName("ParentSiteBox", "ParentSite");
        SetAutomationName("SiteTypeBox", "SiteType");
        SetAutomationName("ExportSiteBox", "Site");
        SetAutomationName("ExportFromPicker", "From");
        SetAutomationName("ExportToPicker", "To");
        SetAutomationName("ExportPassphraseBox", "Passphrase");
        SetAutomationName("ExportConfirmBox", "ConfirmPassphrase");
        SetAutomationName("ImportPackageButton", "ImportPackage");
        SetAutomationName("ImportPassphraseBox", "Passphrase");
        SetAutomationName("CommitImportButton", "CommitImport");
    }

    private void Set(string control, string? key, string? fallback = null)
    {
        var text = key is null ? fallback ?? string.Empty : Lang.Get(key);

        switch (this.FindControl<Control>(control))
        {
            case TextBlock textBlock:
                textBlock.Text = text;
                break;
            case Button button:
                button.Content = text;
                break;
            case ComboBoxItem item:
                item.Content = text;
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

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_detached)
        {
            return;
        }

        _detached = true;
        _vm.ExportRequested -= OnExportRequested;
        App.LanguageChanged -= ApplyLanguage;
    }
}
