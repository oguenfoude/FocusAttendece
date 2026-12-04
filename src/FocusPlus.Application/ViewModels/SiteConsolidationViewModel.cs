using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using FocusPlus.Application.Mvvm;
using FocusPlus.Application.Security;
using FocusPlus.Application.Services;
using FocusPlus.Domain;
using FocusPlus.Domain.Consolidation;
using FocusPlus.Domain.Entities;

namespace FocusPlus.Application.ViewModels;

/// <summary>One site row in the Sites list; wraps the entity plus the display-only fields.</summary>
public sealed class SiteRowVm
{
    public SiteRowVm(Site model, bool arabic)
    {
        Model = model;
        Name = arabic ? model.NameAr : model.NameFr;
        TypeText = model.SiteType == SiteType.MainSite
            ? (arabic ? "المقر الرئيسي" : "Site principal")
            : (arabic ? "فرع" : "Antenne");

        var city = model.City?.Trim();
        var country = model.CountryCode?.Trim();
        Location = (string.IsNullOrWhiteSpace(city), string.IsNullOrWhiteSpace(country)) switch
        {
            (true, true) => "—",
            (false, true) => city!,
            (true, false) => country!,
            _ => $"{city}, {country}"
        };

        Address = string.IsNullOrWhiteSpace(model.Address) ? "—" : model.Address.Trim();
        IsArchived = model.IsArchived;
        EditLabel = arabic ? "تعديل" : "Modifier";
        ArchiveLabel = arabic ? "أرشفة" : "Archiver";
        RestoreLabel = arabic ? "استعادة" : "Restaurer";
    }

    public Site Model { get; }
    public string Id => Model.Id;
    public string Code => Model.Code;
    public string Name { get; }
    public string TypeText { get; }
    public string Location { get; }
    public string Address { get; }
    public bool IsArchived { get; }
    public string EditLabel { get; }
    public string ArchiveLabel { get; }
    public string RestoreLabel { get; }
}

/// <summary>One imported-package line in the consolidation history.</summary>
public sealed class ImportRowVm
{
    public ImportRowVm(SiteImport import, bool arabic)
    {
        Model = import;
        ImportedAtText = DateTime.SpecifyKind(import.ImportedAtUtc, DateTimeKind.Utc)
            .ToLocalTime()
            .ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
        Source = string.IsNullOrWhiteSpace(import.SourceSiteCode)
            ? import.SourceSiteName
            : $"{import.SourceSiteName} ({import.SourceSiteCode})";
        ImportedBy = string.IsNullOrWhiteSpace(import.ImportedBy) ? "—" : import.ImportedBy;
        PackageShort = string.IsNullOrEmpty(import.PackageId)
            ? "—"
            : import.PackageId.Length > 12 ? import.PackageId[..12] + "…" : import.PackageId;
        CountsText = FormatCounts(import.CountsJson, arabic);
    }

    public SiteImport Model { get; }
    public string ImportedAtText { get; }
    public string Source { get; }
    public string ImportedBy { get; }
    public string PackageShort { get; }
    public string CountsText { get; }

    /// <summary>Counts JSON is display data only: a malformed value shows raw, never throws.</summary>
    private static string FormatCounts(string? json, bool arabic)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return "—";
        }

        ConsolidationCounts? counts;
        try
        {
            counts = JsonSerializer.Deserialize<ConsolidationCounts>(json);
        }
        catch (JsonException)
        {
            return json;
        }
        catch (NotSupportedException)
        {
            return json;
        }

        if (counts is null)
        {
            return json;
        }

        return arabic
            ? $"مواقع {counts.Sites} • مصالح {counts.Departments} • قواعد {counts.WorkRules} • موظفون {counts.Employees} • أجهزة {counts.Devices} • بصمات {counts.Punches} • روابط {counts.PunchLinks} • تسويات {counts.Adjustments}"
            : $"Sites {counts.Sites} • Services {counts.Departments} • Règles {counts.WorkRules} • Employés {counts.Employees} • Terminaux {counts.Devices} • Pointages {counts.Punches} • Liens {counts.PunchLinks} • Ajustements {counts.Adjustments}";
    }
}

/// <summary>
/// Sites CRUD plus encrypted branch export and main-site consolidation import. Every mutation is
/// role-gated; no passphrase ever reaches a notification, the log or the import history.
/// </summary>
public sealed class SiteConsolidationViewModel : ObservableObject
{
    private readonly AppHost _host;
    private readonly IUiMessenger _ui;

    private bool _isArabic;
    private bool _isBusy;
    private bool _isLoading;
    private string? _loadError;

    private Site? _editingSite;
    private bool _isEditing;
    private string _code = string.Empty;
    private string _nameAr = string.Empty;
    private string _nameFr = string.Empty;
    private string _address = string.Empty;
    private string _countryCode = "DZ";
    private string _city = string.Empty;
    private string _wilayaCode = string.Empty;
    private int _selectedSiteTypeIndex = 1;
    private string _selectedParentSiteId = string.Empty;

    private string _selectedExportSiteId = string.Empty;
    private DateTimeOffset? _exportFrom;
    private DateTimeOffset? _exportTo;
    private string _exportPassphrase = string.Empty;
    private string _exportPassphraseConfirm = string.Empty;
    private bool _isExporting;

    private bool _isImporting;
    private PackageInfo? _pendingPackage;
    private ConsolidationApplyResult? _pendingPreview;
    private string? _pendingPath;
    private string _importPassphrase = string.Empty;
    private bool _hasPreview;
    private bool _canCommit;
    private bool _canImportHere;

    private string _previewSource = string.Empty;
    private string _previewCreated = string.Empty;
    private string _previewPackageId = string.Empty;
    private string _previewCounts = string.Empty;
    private string _previewConflicts = string.Empty;
    private string _previewSummary = string.Empty;

    public SiteConsolidationViewModel(AppHost host, IUiMessenger ui)
    {
        _host = host;
        _ui = ui;
        _isArabic = host.Session.IsArabic;

        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        NewSiteCommand = new RelayCommand(NewSite, () => !IsBusy);
        EditSiteCommand = new RelayCommand<SiteRowVm>(EditSite, _ => !IsBusy);
        SaveSiteCommand = new AsyncRelayCommand(SaveSiteAsync, () => !IsBusy && IsEditing);
        CancelSiteCommand = new RelayCommand(CancelSite, () => !IsBusy);
        ArchiveSiteCommand = new RelayCommand<SiteRowVm>(row => _ = ArchiveSiteAsync(row), _ => !IsBusy);
        RestoreSiteCommand = new RelayCommand<SiteRowVm>(row => _ = RestoreSiteAsync(row), _ => !IsBusy);

        ExportPackageCommand = new AsyncRelayCommand(StartExport, () => !IsBusy && !IsExporting);
        CommitImportCommand = new AsyncRelayCommand(CommitImportAsync, () => !IsBusy && !IsImporting && HasPreview && CanCommit);
        CancelImportCommand = new RelayCommand(CancelImport, () => !IsBusy && !IsImporting);
        RefreshHistoryCommand = new AsyncRelayCommand(RefreshHistoryAsync, () => !IsBusy);

        _canImportHere = MainSiteExists();
        _previewSummary = Text("راجع الأعداد قبل التأكيد.", "Vérifiez les comptes avant de confirmer.");
        _previewConflicts = Text("لا تعارضات.", "Aucun conflit.");
    }

    public ObservableCollection<SiteRowVm> Sites { get; } = [];

    public ObservableCollection<NamedOption> ParentSites { get; } = [];

    public ObservableCollection<NamedOption> ExportSites { get; } = [];

    public ObservableCollection<ImportRowVm> History { get; } = [];

    public bool HasHistory => History.Count > 0;

    public AsyncRelayCommand RefreshCommand { get; }
    public RelayCommand NewSiteCommand { get; }
    public RelayCommand<SiteRowVm> EditSiteCommand { get; }
    public AsyncRelayCommand SaveSiteCommand { get; }
    public RelayCommand CancelSiteCommand { get; }
    public RelayCommand<SiteRowVm> ArchiveSiteCommand { get; }
    public RelayCommand<SiteRowVm> RestoreSiteCommand { get; }
    public AsyncRelayCommand ExportPackageCommand { get; }
    public AsyncRelayCommand CommitImportCommand { get; }
    public RelayCommand CancelImportCommand { get; }
    public AsyncRelayCommand RefreshHistoryCommand { get; }

    /// <summary>The view opens the save picker and calls <see cref="ExportPackage"/> with the chosen path.</summary>
    public event Action? ExportRequested;

    public bool IsArabic
    {
        get => _isArabic;
        private set => SetProperty(ref _isArabic, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RaiseAllCommandStates();
            }
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    public string? LoadError
    {
        get => _loadError;
        private set
        {
            if (SetProperty(ref _loadError, value))
            {
                OnPropertyChanged(nameof(HasLoadError));
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    public bool HasLoadError => LoadError is not null;

    public bool IsEmpty => !IsLoading && LoadError is null && Sites.Count == 0;

    // ---- Site editor ---------------------------------------------------------------------

    public Site? EditingSite
    {
        get => _editingSite;
        private set => SetProperty(ref _editingSite, value);
    }

    public bool IsEditing
    {
        get => _isEditing;
        private set
        {
            if (SetProperty(ref _isEditing, value))
            {
                SaveSiteCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string Code { get => _code; set => SetProperty(ref _code, value); }
    public string NameAr { get => _nameAr; set => SetProperty(ref _nameAr, value); }
    public string NameFr { get => _nameFr; set => SetProperty(ref _nameFr, value); }
    public string Address { get => _address; set => SetProperty(ref _address, value); }
    public string CountryCode { get => _countryCode; set => SetProperty(ref _countryCode, value); }
    public string City { get => _city; set => SetProperty(ref _city, value); }
    public string WilayaCode { get => _wilayaCode; set => SetProperty(ref _wilayaCode, value); }

    public int SelectedSiteTypeIndex
    {
        get => _selectedSiteTypeIndex;
        set => SetProperty(ref _selectedSiteTypeIndex, value);
    }

    public string SelectedParentSiteId
    {
        get => _selectedParentSiteId;
        set => SetProperty(ref _selectedParentSiteId, value);
    }

    // ---- Export --------------------------------------------------------------------------

    public string SelectedExportSiteId
    {
        get => _selectedExportSiteId;
        set => SetProperty(ref _selectedExportSiteId, value);
    }

    public DateTimeOffset? ExportFrom
    {
        get => _exportFrom;
        set => SetProperty(ref _exportFrom, value);
    }

    public DateTimeOffset? ExportTo
    {
        get => _exportTo;
        set => SetProperty(ref _exportTo, value);
    }

    public string ExportPassphrase
    {
        get => _exportPassphrase;
        set => SetProperty(ref _exportPassphrase, value);
    }

    public string ExportPassphraseConfirm
    {
        get => _exportPassphraseConfirm;
        set => SetProperty(ref _exportPassphraseConfirm, value);
    }

    public bool IsExporting
    {
        get => _isExporting;
        private set
        {
            if (SetProperty(ref _isExporting, value))
            {
                ExportPackageCommand.RaiseCanExecuteChanged();
                IsBusy = value;
            }
        }
    }

    // ---- Import --------------------------------------------------------------------------

    public bool IsImporting
    {
        get => _isImporting;
        private set
        {
            if (SetProperty(ref _isImporting, value))
            {
                CommitImportCommand.RaiseCanExecuteChanged();
                CancelImportCommand.RaiseCanExecuteChanged();
                IsBusy = value;
            }
        }
    }

    /// <summary>Carried for completeness; the VM never needs to deserialize the envelope again.</summary>
    public ConsolidationEnvelope? PendingEnvelope { get; private set; }

    public PackageInfo? PendingPackage
    {
        get => _pendingPackage;
        private set => SetProperty(ref _pendingPackage, value);
    }

    public ConsolidationApplyResult? PendingPreview
    {
        get => _pendingPreview;
        private set => SetProperty(ref _pendingPreview, value);
    }

    public string ImportPassphrase
    {
        get => _importPassphrase;
        set => SetProperty(ref _importPassphrase, value);
    }

    public bool HasPreview
    {
        get => _hasPreview;
        private set
        {
            if (SetProperty(ref _hasPreview, value))
            {
                CommitImportCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool CanCommit
    {
        get => _canCommit;
        private set
        {
            if (SetProperty(ref _canCommit, value))
            {
                CommitImportCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool CanImportHere
    {
        get => _canImportHere;
        private set => SetProperty(ref _canImportHere, value);
    }

    public string PreviewSource { get => _previewSource; private set => SetProperty(ref _previewSource, value); }
    public string PreviewCreated { get => _previewCreated; private set => SetProperty(ref _previewCreated, value); }
    public string PreviewPackageId { get => _previewPackageId; private set => SetProperty(ref _previewPackageId, value); }
    public string PreviewCounts { get => _previewCounts; private set => SetProperty(ref _previewCounts, value); }
    public string PreviewConflicts { get => _previewConflicts; private set => SetProperty(ref _previewConflicts, value); }
    public string PreviewSummary { get => _previewSummary; private set => SetProperty(ref _previewSummary, value); }

    // ---- Refresh -------------------------------------------------------------------------

    /// <summary>Reloads the site list, the parent/export options and the import history.</summary>
    public async Task RefreshAsync()
    {
        IsLoading = true;
        LoadError = null;
        try
        {
            IsArabic = _host.Session.IsArabic;
            var (sites, history) = await Task.Run(() =>
            {
                var allSites = _host.Organization.GetSites(includeArchived: true);
                var imports = _host.Consolidation.History(50);
                return (allSites, imports);
            }).ConfigureAwait(true);

            ApplySites(sites);
            ApplyHistory(history);
        }
        catch (Exception ex)
        {
            _host.Logger.Error("Sites refresh failed.", ex);
            LoadError = Labels.Error(null, IsArabic);
            _ui.Notify(LoadError, UiSeverity.Error);
        }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task RefreshHistoryAsync()
    {
        try
        {
            var history = await Task.Run(() => _host.Consolidation.History(50)).ConfigureAwait(true);
            ApplyHistory(history);
        }
        catch (Exception ex)
        {
            _host.Logger.Error("Consolidation history refresh failed.", ex);
            _ui.Notify(Labels.Error(null, IsArabic), UiSeverity.Error);
        }
    }

    // ---- Site commands -------------------------------------------------------------------

    private void NewSite()
    {
        if (!Allowed(Permission.ManageDepartments))
        {
            return;
        }

        try
        {
            EditingSite = new Site();
            Code = string.Empty;
            NameAr = string.Empty;
            NameFr = string.Empty;
            Address = string.Empty;
            CountryCode = "DZ";
            City = string.Empty;
            WilayaCode = string.Empty;
            SelectedSiteTypeIndex = (int)SiteType.Branch;
            ReloadParentSites();
            SelectedParentSiteId = string.Empty;
            IsEditing = true;
        }
        catch (Exception ex)
        {
            Fail("New site failed.", ex);
        }
    }

    private void EditSite(SiteRowVm? row)
    {
        if (!Allowed(Permission.ManageDepartments))
        {
            return;
        }

        if (row is null)
        {
            return;
        }

        try
        {
            var source = row.Model;
            EditingSite = new Site
            {
                Id = source.Id,
                Code = source.Code,
                NameAr = source.NameAr,
                NameFr = source.NameFr,
                Address = source.Address,
                CountryCode = source.CountryCode,
                City = source.City,
                WilayaCode = source.WilayaCode,
                SiteType = source.SiteType,
                ParentSiteId = source.ParentSiteId,
                IsArchived = source.IsArchived,
                ArchivedAtUtc = source.ArchivedAtUtc,
                ArchiveReason = source.ArchiveReason,
                ArchivedBy = source.ArchivedBy,
                CreatedAtUtc = source.CreatedAtUtc
            };

            Code = source.Code;
            NameAr = source.NameAr;
            NameFr = source.NameFr;
            Address = source.Address ?? string.Empty;
            CountryCode = source.CountryCode;
            City = source.City ?? string.Empty;
            WilayaCode = source.WilayaCode ?? string.Empty;
            SelectedSiteTypeIndex = (int)source.SiteType;
            ReloadParentSites();
            SelectedParentSiteId = source.ParentSiteId ?? string.Empty;
            IsEditing = true;
        }
        catch (Exception ex)
        {
            Fail("Edit site failed.", ex);
        }
    }

    private async Task SaveSiteAsync()
    {
        if (!Allowed(Permission.ManageDepartments))
        {
            return;
        }

        if (EditingSite is not { } site)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(Code) || string.IsNullOrWhiteSpace(NameAr) || string.IsNullOrWhiteSpace(NameFr))
        {
            _ui.Notify(Labels.Error(ErrorCodes.Required, IsArabic), UiSeverity.Error);
            return;
        }

        IsBusy = true;
        try
        {
            site.Code = Code.Trim();
            site.NameAr = NameAr.Trim();
            site.NameFr = NameFr.Trim();
            site.Address = string.IsNullOrWhiteSpace(Address) ? null : Address.Trim();
            site.CountryCode = (CountryCode ?? string.Empty).Trim().ToUpperInvariant();
            site.City = string.IsNullOrWhiteSpace(City) ? null : City.Trim();
            site.WilayaCode = string.IsNullOrWhiteSpace(WilayaCode) ? null : WilayaCode.Trim();
            site.SiteType = SelectedSiteTypeIndex == (int)SiteType.MainSite ? SiteType.MainSite : SiteType.Branch;
            site.ParentSiteId = string.IsNullOrWhiteSpace(SelectedParentSiteId) ? null : SelectedParentSiteId;

            var actor = _host.Session.Actor;
            var result = await Task.Run(() => _host.Organization.SaveSite(site, actor)).ConfigureAwait(true);
            if (!result.Success)
            {
                _ui.Notify(Labels.Error(result.ErrorCode, IsArabic, result.Detail), UiSeverity.Error);
                return;
            }

            _ui.Notify(IsArabic ? "تم حفظ الموقع." : "Site enregistré.", UiSeverity.Success);
            IsEditing = false;
            EditingSite = null;
            await RefreshAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Fail("Save site failed.", ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void CancelSite()
    {
        IsEditing = false;
        EditingSite = null;
    }

    private async Task ArchiveSiteAsync(SiteRowVm? row)
    {
        if (!Allowed(Permission.ManageDepartments))
        {
            return;
        }

        if (row is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var actor = _host.Session.Actor;
            var result = await Task.Run(
                () => _host.Organization.ArchiveSite(row.Model.Id, "archived from Sites page", actor)).ConfigureAwait(true);
            if (!result.Success)
            {
                _ui.Notify(Labels.Error(result.ErrorCode, IsArabic, result.Detail), UiSeverity.Error);
                return;
            }

            _ui.Notify(IsArabic ? "تم أرشفة الموقع." : "Site archivé.", UiSeverity.Warning);
            await RefreshAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Fail("Archive site failed.", ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RestoreSiteAsync(SiteRowVm? row)
    {
        if (!Allowed(Permission.ManageDepartments))
        {
            return;
        }

        if (row is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var actor = _host.Session.Actor;
            var result = await Task.Run(() => _host.Organization.RestoreSite(row.Model.Id, actor)).ConfigureAwait(true);
            if (!result.Success)
            {
                _ui.Notify(Labels.Error(result.ErrorCode, IsArabic, result.Detail), UiSeverity.Error);
                return;
            }

            _ui.Notify(IsArabic ? "تمت استعادة الموقع." : "Site restauré.", UiSeverity.Success);
            await RefreshAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Fail("Restore site failed.", ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---- Export --------------------------------------------------------------------------

    private Task StartExport()
    {
        try
        {
            if (!Allowed(Permission.ManageBackups))
            {
                return Task.CompletedTask;
            }

            if (!ValidateExportInputs())
            {
                return Task.CompletedTask;
            }

            ExportRequested?.Invoke();
        }
        catch (Exception ex)
        {
            Fail("Export start failed.", ex);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Builds the envelope for the selected site and writes the encrypted container to
    /// <paramref name="path"/>. Called by the view after its save picker.
    /// </summary>
    public OperationResult<string> ExportPackage(string path)
    {
        try
        {
            if (!Allowed(Permission.ManageBackups))
            {
                return OperationResult<string>.Fail(ErrorCodes.Forbidden);
            }

            if (string.IsNullOrWhiteSpace(path))
            {
                _ui.Notify(Labels.Error(ErrorCodes.ValidationFailed, IsArabic), UiSeverity.Error);
                return OperationResult<string>.Fail(ErrorCodes.ValidationFailed, "path.required");
            }

            if (!ValidateExportInputs())
            {
                return OperationResult<string>.Fail(ErrorCodes.ValidationFailed);
            }

            var site = _host.Organization.GetSites(includeArchived: true)
                .FirstOrDefault(s => string.Equals(s.Id, SelectedExportSiteId, StringComparison.Ordinal));
            if (site is null)
            {
                _ui.Notify(Labels.Error(ErrorCodes.NotFound, IsArabic), UiSeverity.Error);
                return OperationResult<string>.Fail(ErrorCodes.NotFound);
            }

            if (site.SiteType == SiteType.MainSite)
            {
                _ui.Notify(
                    IsArabic
                        ? "تصدير المقر الرئيسي ممكن لكنه ليس دمجاً."
                        : "L'export du siège est possible mais ce n'est pas une consolidation.",
                    UiSeverity.Info);
            }

            IsExporting = true;
            var version = typeof(AppHost).Assembly.GetName().Version is { } v ? v.ToString(3) : "1.1.0";
            var envelope = _host.Consolidation.Export(
                site.Id,
                version,
                ExportFrom is { } from ? DateTime.SpecifyKind(from.Date, DateTimeKind.Utc) : null,
                ExportTo is { } to ? DateTime.SpecifyKind(to.Date, DateTimeKind.Utc) : null);

            var passphrase = ExportPassphrase.Trim();
            var result = _host.Packages.Export(envelope, passphrase, path);
            if (!result.Success)
            {
                _ui.Notify(Labels.Error(result.ErrorCode, IsArabic, result.Detail), UiSeverity.Error);
                return OperationResult<string>.Fail(result.ErrorCode ?? ErrorCodes.PackageInvalid, result.Detail);
            }

            ExportPassphrase = string.Empty;
            ExportPassphraseConfirm = string.Empty;
            _ui.Notify(IsArabic ? "تم تصدير الحزمة." : "Paquet exporté.", UiSeverity.Success);
            return OperationResult<string>.Ok(path);
        }
        catch (Exception ex)
        {
            Fail("Package export failed.", ex);
            return OperationResult<string>.Fail(ErrorCodes.PackageInvalid);
        }
        finally
        {
            IsExporting = false;
        }
    }

    private bool ValidateExportInputs()
    {
        if (string.IsNullOrWhiteSpace(SelectedExportSiteId))
        {
            _ui.Notify(Labels.Error(ErrorCodes.Required, IsArabic), UiSeverity.Error);
            return false;
        }

        var hint = IsArabic
            ? "8 أحرف على الأقل، تُطلب عند الاستيراد"
            : "8 caractères minimum, demandée à l'import";
        var passphrase = ExportPassphrase.Trim();
        if (passphrase.Length is < PackageService.MinPassphraseLength or > PackageService.MaxPassphraseLength)
        {
            _ui.Notify(Labels.Error(ErrorCodes.ValidationFailed, IsArabic, hint), UiSeverity.Error);
            return false;
        }

        if (!string.Equals(passphrase, ExportPassphraseConfirm.Trim(), StringComparison.Ordinal))
        {
            _ui.Notify(
                Labels.Error(
                    ErrorCodes.ValidationFailed,
                    IsArabic,
                    IsArabic
                        ? $"كلمتا العبور غير متطابقتين. {hint}"
                        : $"Les deux phrases de passe ne correspondent pas. {hint}"),
                UiSeverity.Error);
            return false;
        }

        if (ExportFrom is { } from && ExportTo is { } to && from > to)
        {
            _ui.Notify(Labels.Error(ErrorCodes.InvalidRange, IsArabic), UiSeverity.Error);
            return false;
        }

        return true;
    }

    // ---- Import --------------------------------------------------------------------------

    /// <summary>
    /// Decrypts and validates the package, stores the metadata and performs a rolled-back dry run
    /// so the preview reflects real merge decisions. Called by the view after its open picker.
    /// </summary>
    public OperationResult<PackageInfo> InspectPackage(string path)
    {
        try
        {
            if (!Allowed(Permission.RestoreBackups))
            {
                return OperationResult<PackageInfo>.Fail(ErrorCodes.Forbidden);
            }

            if (string.IsNullOrWhiteSpace(path))
            {
                _ui.Notify(Labels.Error(ErrorCodes.PackageInvalid, IsArabic), UiSeverity.Error);
                return OperationResult<PackageInfo>.Fail(ErrorCodes.PackageInvalid, "package.path");
            }

            if (!MainSiteExists())
            {
                CanImportHere = false;
                _ui.Notify(Labels.Error(ErrorCodes.NotFound, IsArabic), UiSeverity.Error);
                return OperationResult<PackageInfo>.Fail(ErrorCodes.NotFound);
            }

            CanImportHere = true;
            IsImporting = true;
            var passphrase = ImportPassphrase.Trim();
            var actor = _host.Session.Actor;

            var inspected = _host.Packages.Inspect(path, passphrase);
            if (!inspected.Success || inspected.Value is null)
            {
                _ui.Notify(Labels.Error(inspected.ErrorCode, IsArabic, inspected.Detail), UiSeverity.Error);
                return OperationResult<PackageInfo>.Fail(
                    inspected.ErrorCode ?? ErrorCodes.PackageInvalid,
                    inspected.Detail);
            }

            PendingPackage = inspected.Value;
            PendingEnvelope = null;
            _pendingPath = path;

            var preview = _host.Packages.Import(path, passphrase, actor, commit: false);
            if (!preview.Success || preview.Value is null)
            {
                ClearImport();
                _ui.Notify(Labels.Error(preview.ErrorCode, IsArabic, preview.Detail), UiSeverity.Error);
                return OperationResult<PackageInfo>.Fail(
                    preview.ErrorCode ?? ErrorCodes.PackageInvalid,
                    preview.Detail);
            }

            PendingPreview = preview.Value;
            PendingEnvelope = null;
            HasPreview = true;
            CanCommit = !preview.Value.AlreadyImported;
            PopulatePreview(inspected.Value, preview.Value);

            if (preview.Value.AlreadyImported)
            {
                _ui.Notify(
                    IsArabic ? "هذه الحزمة مستوردة مسبقاً." : "Ce paquet a déjà été importé.",
                    UiSeverity.Warning);
            }

            return OperationResult<PackageInfo>.Ok(inspected.Value);
        }
        catch (Exception ex)
        {
            Fail("Package inspection failed.", ex);
            return OperationResult<PackageInfo>.Fail(ErrorCodes.PackageInvalid);
        }
        finally
        {
            IsImporting = false;
        }
    }

    /// <summary>Commits the previewed package. The passphrase is still held in memory by design.</summary>
    public OperationResult<ConsolidationApplyResult> CommitImport()
    {
        try
        {
            if (!Allowed(Permission.RestoreBackups))
            {
                return OperationResult<ConsolidationApplyResult>.Fail(ErrorCodes.Forbidden);
            }

            if (!HasPreview || !CanCommit || PendingPackage is null || string.IsNullOrWhiteSpace(_pendingPath))
            {
                _ui.Notify(Labels.Error(ErrorCodes.NotFound, IsArabic), UiSeverity.Error);
                return OperationResult<ConsolidationApplyResult>.Fail(ErrorCodes.NotFound);
            }

            // The file may have been replaced between preview and commit: never commit bytes
            // that were not counted in the preview.
            var currentHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(_pendingPath)))
                .ToLowerInvariant();
            if (!string.Equals(currentHash, PendingPackage.PackageSha256, StringComparison.OrdinalIgnoreCase))
            {
                _ui.Notify(
                    IsArabic ? "تغيرت الحزمة بعد المعاينة." : "Le paquet a changé depuis l'aperçu.",
                    UiSeverity.Error);
                return OperationResult<ConsolidationApplyResult>.Fail(ErrorCodes.PackageInvalid);
            }

            IsImporting = true;
            var result = _host.Packages.Import(_pendingPath, ImportPassphrase.Trim(), _host.Session.Actor, commit: true);
            if (!result.Success || result.Value is null)
            {
                _ui.Notify(Labels.Error(result.ErrorCode, IsArabic, result.Detail), UiSeverity.Error);
                return OperationResult<ConsolidationApplyResult>.Fail(
                    result.ErrorCode ?? ErrorCodes.PackageInvalid,
                    result.Detail);
            }

            ClearImport();
            ImportPassphrase = string.Empty;
            _ui.Notify(IsArabic ? "تم استيراد الحزمة بنجاح." : "Paquet importé avec succès.", UiSeverity.Success);

            ApplySites(_host.Organization.GetSites(includeArchived: true));
            ApplyHistory(_host.Consolidation.History(50));
            return OperationResult<ConsolidationApplyResult>.Ok(result.Value);
        }
        catch (Exception ex)
        {
            Fail("Package import failed.", ex);
            return OperationResult<ConsolidationApplyResult>.Fail(ErrorCodes.PackageInvalid);
        }
        finally
        {
            IsImporting = false;
        }
    }

    private Task CommitImportAsync()
    {
        CommitImport();
        return Task.CompletedTask;
    }

    private void CancelImport()
    {
        ClearImport();
        ImportPassphrase = string.Empty;
    }

    private void ClearImport()
    {
        PendingPackage = null;
        PendingPreview = null;
        PendingEnvelope = null;
        _pendingPath = null;
        HasPreview = false;
        CanCommit = false;
        PreviewSource = string.Empty;
        PreviewCreated = string.Empty;
        PreviewPackageId = string.Empty;
        PreviewCounts = string.Empty;
        PreviewConflicts = Text("لا تعارضات.", "Aucun conflit.");
        PreviewSummary = Text("راجع الأعداد قبل التأكيد.", "Vérifiez les comptes avant de confirmer.");
    }

    private void PopulatePreview(PackageInfo info, ConsolidationApplyResult preview)
    {
        PreviewSource = string.IsNullOrWhiteSpace(info.SourceSiteCode)
            ? info.SourceSiteName
            : $"{info.SourceSiteName} ({info.SourceSiteCode})";
        PreviewCreated = DateTime.SpecifyKind(info.CreatedAtUtc, DateTimeKind.Utc)
            .ToLocalTime()
            .ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
        PreviewPackageId = info.PackageId;
        PreviewCounts = FormatCounts(info.Counts);

        var conflicts = preview.Conflicts;
        PreviewConflicts = conflicts.Count == 0
            ? Text("لا تعارضات.", "Aucun conflit.")
            : string.Join(
                Environment.NewLine,
                conflicts.Select(c => string.IsNullOrWhiteSpace(c.Detail)
                    ? $"{c.Entity} • {c.Key} → {LocalizedAction(c.Action)}"
                    : $"{c.Entity} • {c.Key} → {LocalizedAction(c.Action)} ({c.Detail})"));

        PreviewSummary = Text("راجع الأعداد قبل التأكيد.", "Vérifiez les comptes avant de confirmer.");
    }

    private string FormatCounts(ConsolidationCounts counts) => string.Join(
        Environment.NewLine,
        new[]
        {
            $"{Text("المواقع", "Sites")}: {counts.Sites}",
            $"{Text("المصالح", "Services")}: {counts.Departments}",
            $"{Text("قواعد العمل", "Règles de travail")}: {counts.WorkRules}",
            $"{Text("الموظفون", "Employés")}: {counts.Employees}",
            $"{Text("الأجهزة", "Terminaux")}: {counts.Devices}",
            $"{Text("البصمات", "Pointages")}: {counts.Punches}",
            $"{Text("الروابط", "Liens")}: {counts.PunchLinks}",
            $"{Text("التسويات", "Ajustements")}: {counts.Adjustments}"
        });

    private string LocalizedAction(string action) => action switch
    {
        "renamed" => Text("أعيدت التسمية", "renommé"),
        "skipped" => Text("تم التخطي", "ignoré"),
        _ => action
    };

    // ---- Shared helpers ------------------------------------------------------------------

    private void ApplySites(IReadOnlyList<Site> sites)
    {
        var arabic = IsArabic;
        Sites.Clear();
        foreach (var site in sites
                     .OrderBy(s => s.IsArchived)
                     .ThenBy(s => s.Code, StringComparer.OrdinalIgnoreCase))
        {
            Sites.Add(new SiteRowVm(site, arabic));
        }

        ReloadExportSites(sites);
        ReloadParentSites(sites);
        CanImportHere = sites.Any(s => !s.IsArchived && s.SiteType == SiteType.MainSite);
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void ApplyHistory(IReadOnlyList<SiteImport> history)
    {
        var arabic = IsArabic;
        History.Clear();
        foreach (var import in history)
        {
            History.Add(new ImportRowVm(import, arabic));
        }

        OnPropertyChanged(nameof(HasHistory));
    }

    private void ReloadExportSites(IReadOnlyList<Site> sites)
    {
        var arabic = IsArabic;
        var previous = SelectedExportSiteId;
        ExportSites.Clear();
        foreach (var site in sites
                     .Where(s => !s.IsArchived)
                     .OrderBy(s => s.Code, StringComparer.OrdinalIgnoreCase))
        {
            ExportSites.Add(new NamedOption(site.Id, $"{site.Code} — {(arabic ? site.NameAr : site.NameFr)}"));
        }

        SelectedExportSiteId = ExportSites.Any(o => string.Equals(o.Id, previous, StringComparison.Ordinal))
            ? previous
            : ExportSites.Count > 0 ? ExportSites[0].Id : string.Empty;
    }

    private void ReloadParentSites(IReadOnlyList<Site>? sites = null)
    {
        var arabic = IsArabic;
        var editingId = EditingSite?.Id;
        var all = sites ?? _host.Organization.GetSites(includeArchived: true);
        var previous = SelectedParentSiteId;

        ParentSites.Clear();
        ParentSites.Add(new NamedOption(string.Empty, arabic ? "بدون موقع أب" : "Aucun site parent"));
        foreach (var site in all
                     .Where(s => !s.IsArchived && !string.Equals(s.Id, editingId, StringComparison.Ordinal))
                     .OrderBy(s => s.Code, StringComparer.OrdinalIgnoreCase))
        {
            ParentSites.Add(new NamedOption(site.Id, $"{site.Code} — {(arabic ? site.NameAr : site.NameFr)}"));
        }

        SelectedParentSiteId = ParentSites.Any(o => string.Equals(o.Id, previous, StringComparison.Ordinal))
            ? previous
            : string.Empty;
    }

    private bool MainSiteExists() =>
        _host.Organization.GetSites().Any(s => s.SiteType == SiteType.MainSite);

    private bool Allowed(Permission permission)
    {
        var denied = _host.Access.Ensure(permission);
        if (denied.Success)
        {
            return true;
        }

        _ui.Notify(Labels.Error(denied.ErrorCode, IsArabic), UiSeverity.Warning);
        return false;
    }

    private void Fail(string context, Exception ex)
    {
        _host.Logger.Error(context, ex);
        _ui.Notify(Labels.Error(null, IsArabic), UiSeverity.Error);
    }

    private string Text(string arabic, string french) => IsArabic ? arabic : french;

    private void RaiseAllCommandStates()
    {
        RefreshCommand.RaiseCanExecuteChanged();
        NewSiteCommand.RaiseCanExecuteChanged();
        EditSiteCommand.RaiseCanExecuteChanged();
        SaveSiteCommand.RaiseCanExecuteChanged();
        CancelSiteCommand.RaiseCanExecuteChanged();
        ArchiveSiteCommand.RaiseCanExecuteChanged();
        RestoreSiteCommand.RaiseCanExecuteChanged();
        ExportPackageCommand.RaiseCanExecuteChanged();
        CommitImportCommand.RaiseCanExecuteChanged();
        CancelImportCommand.RaiseCanExecuteChanged();
        RefreshHistoryCommand.RaiseCanExecuteChanged();
    }
}
