using FocusPlus.Domain;

namespace FocusPlus.Application.Security;

/// <summary>Every UI-visible action that requires an explicit role decision.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Naming",
    "CA1711:Identifiers should not have incorrect suffix",
    Justification = "Permission is the domain term used across the application and its contracts.")]
public enum Permission
{
    ViewDashboard = 0,
    ViewAttendance = 1,
    ViewEmployees = 2,
    ViewDevices = 3,
    ManageEmployees = 4,
    ManageAttendance = 5,
    ExportData = 6,
    PullPunches = 7,
    ChangeOwnPassword = 8,
    ManagePreferences = 9,
    ArchiveEmployees = 10,
    DeleteDeviceUser = 11,
    ManageDevices = 12,
    ManageDeviceNetwork = 13,
    ImportDeviceUsers = 14,
    ManageDepartments = 15,
    ManageRules = 16,
    ManageBackups = 17,
    RestoreBackups = 18,
    ManageOperators = 19,
    ManageBranding = 20
}

/// <summary>
/// Single source of truth for role enforcement. Denies by default: an unauthenticated session and
/// every permission outside the operator allow-list require <see cref="UserRole.SuperAdmin"/>.
/// </summary>
public sealed class AccessService(AppSession session)
{
    public bool IsSuperAdmin => session.User?.Role == UserRole.SuperAdmin;

    public bool Can(Permission permission) => IsSuperAdmin || IsOperatorPermission(permission);

    public OperationResult Ensure(Permission permission) =>
        Can(permission) ? OperationResult.Ok() : OperationResult.Fail(ErrorCodes.Forbidden);

    private static bool IsOperatorPermission(Permission permission) => permission is
        Permission.ViewDashboard
        or Permission.ViewAttendance
        or Permission.ViewEmployees
        or Permission.ViewDevices
        or Permission.ManageEmployees
        or Permission.ManageAttendance
        or Permission.ExportData
        or Permission.PullPunches
        or Permission.ChangeOwnPassword
        or Permission.ManagePreferences;
}
