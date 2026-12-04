using System.Globalization;
using FocusPlus.Application.Mvvm;
using FocusPlus.Application.Security;
using FocusPlus.Application.Services;
using FocusPlus.Domain.Entities;

namespace FocusPlus.Application.ViewModels;

/// <summary>One label/value pair in the retention summary (months, days, exposure, oldest record).</summary>
public sealed record RetentionBucketVm(string Label, string Value);

/// <summary>
/// Read-only ANPDP register: declaration status, processing purposes, data categories, retention,
/// data-subject rights, legal basis, security measures, record counts and the register export.
/// </summary>
public sealed class ComplianceViewModel(AppHost host, IUiMessenger ui) : ObservableObject
{
    private static readonly ComplianceSnapshot EmptySnapshot = new(
        Employees: 0,
        ArchivedEmployees: 0,
        Punches: 0,
        Devices: 0,
        Adjustments: 0,
        BiometricTemplates: 0,
        OldestPunchUtc: null,
        PunchesBeyondRetention: 0,
        AnpdpDeclared: false,
        AnpdpDeclarationRef: null,
        AnpdpDeclaredAtUtc: null,
        DpoName: null,
        DpoContact: null,
        CountryCode: "DZ",
        ControllerName: "FocusPlus");

    private readonly ComplianceService _service = new(host);
    private readonly IUiMessenger _ui = ui;

    private AsyncRelayCommand? _refreshCommand;
    private AsyncRelayCommand? _exportRegisterCommand;
    private bool _isBusy;
    private bool _hasSnapshot;
    private string _loadError = string.Empty;
    private string _employeesText = "0";
    private string _archivedEmployeesText = "0";
    private string _punchesText = "0";
    private string _devicesText = "0";
    private string _adjustmentsText = "0";
    private string _biometricTemplatesText = "0";
    private string _oldestPunchText = "—";
    private string _punchesBeyondRetentionText = "0";
    private string _controllerName = string.Empty;
    private bool _anpdpDeclared;
    private string _declarationStatusText = string.Empty;
    private string _declarationRefText = "—";
    private string _declarationDateText = "—";
    private string _dpoNameText = "—";
    private string _dpoContactText = "—";
    private string _purposesText = string.Empty;
    private string _dataCategoriesText = string.Empty;
    private string _rightsText = string.Empty;
    private string _legalBasisText = string.Empty;
    private string _securityMeasuresText = string.Empty;
    private string _retentionText = string.Empty;
    private string _profileSummary = string.Empty;
    private string _emptyText = string.Empty;
    private IReadOnlyList<RetentionBucketVm> _retention = [];

    /// <summary>Raised by <see cref="ExportRegisterCommand"/>; the view owns the file picker.</summary>
    public event Action? ExportRequested;

    public AsyncRelayCommand RefreshCommand => _refreshCommand ??= new AsyncRelayCommand(RefreshAsync, () => !IsBusy);

    public AsyncRelayCommand ExportRegisterCommand => _exportRegisterCommand ??=
        new AsyncRelayCommand(
            () =>
            {
                ExportRequested?.Invoke();
                return Task.CompletedTask;
            },
            () => !IsBusy && host.Access.Can(Permission.ExportData));

    public bool IsArabic => host.Session.IsArabic;

    public ComplianceSnapshot Snapshot { get; private set; } = EmptySnapshot;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RaiseAllCommandStates();
                NotifyState();
            }
        }
    }

    public bool HasSnapshot
    {
        get => _hasSnapshot;
        private set
        {
            if (SetProperty(ref _hasSnapshot, value))
            {
                NotifyState();
            }
        }
    }

    public string LoadError
    {
        get => _loadError;
        private set
        {
            if (SetProperty(ref _loadError, value))
            {
                NotifyState();
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(LoadError);

    public bool ShowLoading => IsBusy && !HasSnapshot;

    public bool ShowContent => HasSnapshot && !HasError;

    public bool IsEmpty => HasSnapshot && Snapshot.Employees == 0 && Snapshot.Punches == 0;

    public bool ShowEmpty => ShowContent && IsEmpty;

    public string EmployeesText => _employeesText;
    public string ArchivedEmployeesText => _archivedEmployeesText;
    public string PunchesText => _punchesText;
    public string DevicesText => _devicesText;
    public string AdjustmentsText => _adjustmentsText;
    public string BiometricTemplatesText => _biometricTemplatesText;
    public string OldestPunchText => _oldestPunchText;
    public string PunchesBeyondRetentionText => _punchesBeyondRetentionText;
    public string ControllerName => _controllerName;
    public bool AnpdpDeclared => _anpdpDeclared;
    public string DeclarationStatusText => _declarationStatusText;
    public string DeclarationRefText => _declarationRefText;
    public string DeclarationDateText => _declarationDateText;
    public string DpoNameText => _dpoNameText;
    public string DpoContactText => _dpoContactText;
    public string PurposesText => _purposesText;
    public string DataCategoriesText => _dataCategoriesText;
    public string RightsText => _rightsText;
    public string LegalBasisText => _legalBasisText;
    public string SecurityMeasuresText => _securityMeasuresText;
    public string RetentionText => _retentionText;
    public string ProfileSummary => _profileSummary;
    public string EmptyText => _emptyText;
    public IReadOnlyList<RetentionBucketVm> Retention => _retention;

    /// <summary>Database read backed by <see cref="ComplianceService.GetSnapshot"/>; never throws.</summary>
    public Task Refresh() => RefreshAsync();

    public async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        LoadError = string.Empty;
        try
        {
            var (snapshot, profile) = await Task.Run(
                () => (_service.GetSnapshot(), _service.GetProfile())).ConfigureAwait(true);
            Snapshot = snapshot;
            Apply(snapshot, profile);
            HasSnapshot = true;
        }
        catch (Exception ex)
        {
            host.Logger.Error("Compliance register refresh failed.", ex);
            LoadError = IsArabic
                ? "تعذر تحميل البيانات. تحقق من الاتصال ثم أعد المحاولة."
                : "Impossible de charger les données. Vérifiez la connexion puis réessayez.";
            _ui.Notify(LoadError, UiSeverity.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Exports the register through the service. Guards the export permission and converts every
    /// failure into a result the view can surface without an exception crossing the UI thread.
    /// </summary>
    public OperationResult<string> TryExportRegister(string path)
    {
        var denied = host.Access.Ensure(Permission.ExportData);
        if (!denied.Success)
        {
            return OperationResult<string>.Fail(denied.ErrorCode ?? ErrorCodes.Forbidden);
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            return OperationResult<string>.Fail(ErrorCodes.Required);
        }

        try
        {
            var written = _service.ExportRegisterCsv(path, IsArabic, host.Session.Actor);
            return OperationResult<string>.Ok(written);
        }
        catch (Exception ex)
        {
            host.Logger.Error("Compliance register export failed.", ex);
            return OperationResult<string>.Fail(ErrorCodes.ValidationFailed);
        }
    }

    /// <summary>Attendance-style export helper: returns the written path, or an empty string on failure.</summary>
    public string ExportRegister(string path) =>
        TryExportRegister(path) is { Success: true, Value: { } written } ? written : string.Empty;

    private void RaiseAllCommandStates()
    {
        _refreshCommand?.RaiseCanExecuteChanged();
        _exportRegisterCommand?.RaiseCanExecuteChanged();
    }

    private void NotifyState() =>
        OnPropertyChanged(
            nameof(HasError),
            nameof(ShowLoading),
            nameof(ShowContent),
            nameof(IsEmpty),
            nameof(ShowEmpty));

    private void Apply(ComplianceSnapshot snapshot, LegalProfile profile)
    {
        var arabic = IsArabic;
        var culture = CultureInfo.InvariantCulture;

        _employeesText = snapshot.Employees.ToString(culture);
        _archivedEmployeesText = snapshot.ArchivedEmployees.ToString(culture);
        _punchesText = snapshot.Punches.ToString(culture);
        _devicesText = snapshot.Devices.ToString(culture);
        _adjustmentsText = snapshot.Adjustments.ToString(culture);
        _biometricTemplatesText = snapshot.BiometricTemplates.ToString(culture);
        _oldestPunchText = snapshot.OldestPunchUtc is { } oldest
            ? oldest.ToLocalTime().ToString("dd/MM/yyyy", culture)
            : "—";
        _punchesBeyondRetentionText = snapshot.PunchesBeyondRetention.ToString(culture);
        _controllerName = string.IsNullOrWhiteSpace(snapshot.ControllerName) ? "—" : snapshot.ControllerName;

        _anpdpDeclared = snapshot.AnpdpDeclared;
        _declarationStatusText = snapshot.AnpdpDeclared
            ? (arabic ? "مصرح به" : "Déclarée")
            : (arabic ? "غير مصرح به" : "Non déclarée");
        _declarationRefText = Blank(snapshot.AnpdpDeclarationRef);
        _declarationDateText = snapshot.AnpdpDeclaredAtUtc is { } declaredAt
            ? declaredAt.ToUniversalTime().ToString("dd/MM/yyyy", culture)
            : "—";
        _dpoNameText = Blank(snapshot.DpoName);
        _dpoContactText = Blank(snapshot.DpoContact);

        _purposesText = arabic
            ? "إدارة حضور الموظفين وضبط أوقات العمل وحساب الأجور والتعويضات والامتثال لالتزامات صاحب العمل القانونية."
            : "Gestion de la présence, du temps de travail, de la paie et des indemnités, et respect des obligations légales de l'employeur.";
        _dataCategoriesText = arabic
            ? "الهوية المهنية (الاسم، رقم التسجيل، المصلحة)، قالب البصمة أو الوجه، سجلات الحضور والانصراف، العطل والمهمات ورخص الخروج، بيانات الاتصال."
            : "Identité professionnelle (nom, matricule, service), gabarit d'empreinte ou de visage, pointages, congés, missions et autorisations de sortie, coordonnées.";
        _rightsText = arabic
            ? "الحق في الاطلاع على المعطيات وتصحيحها خلال 10 أيام، والحق في الاعتراض، والحق في معرفة الغرض ومدة الحفظ."
            : "Droit d'accès, de rectification sous 10 jours, d'opposition, et d'information sur la finalité et la durée de conservation.";
        _legalBasisText = arabic
            ? "القانون 18-07 لحماية المعطيات ذات الطابع الشخصي، والأمر 06-03 المتعلق بالقانون الأساسي العام للوظيفة العمومية، والقانون 90-11 المتعلق بعلاقات العمل."
            : "Loi 18-07 sur la protection des données personnelles, ordonnance 06-03 portant statut général de la fonction publique, loi 90-11 relative aux relations de travail.";
        _securityMeasuresText = arabic
            ? "قاعدة بيانات محلية على جهاز المؤسسة، وصول محمي بكلمة مرور، كلمات مرور مجزأة PBKDF2، أدوار مفروضة، سجل تدقيق لكل عملية، حزم دمج مشفرة AES-256-GCM، ونسخ احتياطي يومي موثق."
            : "Base locale sur le poste de l'établissement, accès protégé par mot de passe, mots de passe PBKDF2, rôles appliqués, journal d'audit, paquets de consolidation AES-256-GCM et sauvegarde quotidienne vérifiée.";

        _retentionText = (arabic
                ? "تُحفظ سجلات البصمات الخام {0} شهراً، وتُحذف القوالب البيومترية عند انتهاء علاقة العمل، وتُحفظ سجلات الأجور للمدة القانونية."
                : "Les pointages bruts sont conservés {0} mois, les gabarits biométriques sont détruits à la fin de la relation de travail, les registres de paie sont conservés pendant la durée légale.")
            .Replace("{0}", profile.RawPunchRetentionMonths.ToString(culture), StringComparison.Ordinal);

        _profileSummary = arabic
            ? $"{Num(profile.WeeklyHoursLimit)} س/أسبوع · {Num(profile.DailyHoursLimit)} س/يوم · إضافي ×{Num(profile.OvertimeMinMultiplier)} · ليلي ×{Num(profile.NightMultiplier)} · عطلة ×{Num(profile.HolidayMultiplier)} · راحة {Labels.Day((DayOfWeek)profile.WeeklyRestDay, arabic: true)}"
            : $"{Num(profile.WeeklyHoursLimit)} h/sem · {Num(profile.DailyHoursLimit)} h/j · sup. ×{Num(profile.OvertimeMinMultiplier)} · nuit ×{Num(profile.NightMultiplier)} · férié ×{Num(profile.HolidayMultiplier)} · repos {Labels.Day((DayOfWeek)profile.WeeklyRestDay, arabic: false)}";

        _emptyText = arabic
            ? "لا توجد سجلات بعد. ستظهر هنا معطيات المعالجة بمجرد تسجيل الموظفين والبصمات."
            : "Aucun enregistrement pour le moment. Le registre se remplira dès le premier employé et le premier pointage.";

        _retention =
        [
            new RetentionBucketVm(
                arabic ? "حفظ البصمات (أشهر)" : "Conservation des pointages (mois)",
                profile.RawPunchRetentionMonths.ToString(culture)),
            new RetentionBucketVm(
                arabic ? "حفظ البصمة البيومترية بعد المغادرة (أيام)" : "Conservation biométrique après départ (jours)",
                profile.BiometricRetentionDaysAfterExit.ToString(culture)),
            new RetentionBucketVm(
                arabic ? "انتهت مدة الحفظ" : "Conservation dépassée",
                snapshot.PunchesBeyondRetention.ToString(culture)),
            new RetentionBucketVm(
                arabic ? "أقدم سجل" : "Plus ancien enregistrement",
                _oldestPunchText)
        ];

        OnPropertyChanged(
            nameof(Snapshot),
            nameof(EmployeesText),
            nameof(ArchivedEmployeesText),
            nameof(PunchesText),
            nameof(DevicesText),
            nameof(AdjustmentsText),
            nameof(BiometricTemplatesText),
            nameof(OldestPunchText),
            nameof(PunchesBeyondRetentionText),
            nameof(ControllerName),
            nameof(AnpdpDeclared),
            nameof(DeclarationStatusText),
            nameof(DeclarationRefText),
            nameof(DeclarationDateText),
            nameof(DpoNameText),
            nameof(DpoContactText),
            nameof(PurposesText),
            nameof(DataCategoriesText),
            nameof(RightsText),
            nameof(LegalBasisText),
            nameof(SecurityMeasuresText),
            nameof(RetentionText),
            nameof(ProfileSummary),
            nameof(EmptyText),
            nameof(Retention));
        NotifyState();
    }

    private static string Blank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "—" : value.Trim();

    private static string Num(double value) =>
        value.ToString("0.##", CultureInfo.InvariantCulture);
}
