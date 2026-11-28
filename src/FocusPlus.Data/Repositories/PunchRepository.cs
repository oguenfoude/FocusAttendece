using Dapper;
using FocusPlus.Domain.Entities;

namespace FocusPlus.Data.Repositories;

public sealed class PunchRepository(IConnectionFactory factory) : RepositoryBase(factory)
{
    /// <summary>
    /// Explicit projection kept to the Punch shape. The effective employee is
    /// COALESCE(raw EmployeeId, link EmployeeId) so scans imported before their
    /// employee existed still reach attendance without rewriting Punches.
    /// </summary>
    private const string PunchProjection =
        """
        SELECT p.Id AS Id,
               COALESCE(p.EmployeeId, l.EmployeeId) AS EmployeeId,
               p.DeviceId AS DeviceId,
               p.DeviceSerial AS DeviceSerial,
               p.DevicePin AS DevicePin,
               p.PunchTimeUtc AS PunchTimeUtc,
               p.PunchTimeLocal AS PunchTimeLocal,
               p.VerifyMode AS VerifyMode,
               p.PunchState AS PunchState,
               p.WorkCode AS WorkCode,
               p.Source AS Source,
               p.IsManual AS IsManual,
               p.DedupeKey AS DedupeKey,
               p.ReceivedAtUtc AS ReceivedAtUtc,
               p.Note AS Note
          FROM Punches p
          LEFT JOIN PunchEmployeeLinks l ON l.PunchId = CAST(p.Id AS TEXT)
        """;

    /// <summary>
    /// Inserts raw scans, ignoring duplicates through the unique dedupe key. Returns inserted rows.
    /// Punches are insert-only: EmployeeId is resolved once, here, from the PIN known at insert time.
    /// </summary>
    public int InsertBatch(IReadOnlyCollection<Punch> punches)
    {
        if (punches.Count == 0)
        {
            return 0;
        }

        using var connection = Factory.Open();
        using var transaction = connection.BeginTransaction();
        var inserted = 0;
        foreach (var punch in punches)
        {
            inserted += connection.Execute(
                """
                INSERT OR IGNORE INTO Punches (EmployeeId, DeviceId, DeviceSerial, DevicePin, PunchTimeUtc,
                                               PunchTimeLocal, VerifyMode, PunchState, WorkCode, Source, IsManual,
                                               DedupeKey, ReceivedAtUtc, Note)
                VALUES (COALESCE(NULLIF(@EmployeeId, ''),
                                 (SELECT e.Id FROM Employees e
                                   WHERE e.DevicePin = @DevicePin
                                   ORDER BY e.IsArchived, e.CreatedAtUtc
                                   LIMIT 1)),
                        @DeviceId, @DeviceSerial, @DevicePin, @PunchTimeUtc, @PunchTimeLocal,
                        @VerifyMode, @PunchState, @WorkCode, @Source, @IsManual, @DedupeKey, @ReceivedAtUtc, @Note);
                """,
                punch,
                transaction);
        }

        transaction.Commit();
        return inserted;
    }

    public IReadOnlyList<Punch> GetByRange(DateTime fromLocalInclusive, DateTime toLocalExclusive)
    {
        using var connection = Factory.Open();
        return connection.Query<Punch>(
            $"""
            {PunchProjection}
             WHERE p.PunchTimeLocal >= @fromLocalInclusive AND p.PunchTimeLocal < @toLocalExclusive
             ORDER BY p.PunchTimeLocal;
            """,
            new { fromLocalInclusive, toLocalExclusive }).ToList();
    }

    public IReadOnlyList<Punch> GetForEmployee(string employeeId, DateTime fromLocalInclusive, DateTime toLocalExclusive)
    {
        using var connection = Factory.Open();
        return connection.Query<Punch>(
            $"""
            {PunchProjection}
             WHERE COALESCE(p.EmployeeId, l.EmployeeId) = @employeeId
               AND p.PunchTimeLocal >= @fromLocalInclusive AND p.PunchTimeLocal < @toLocalExclusive
             ORDER BY p.PunchTimeLocal;
            """,
            new { employeeId, fromLocalInclusive, toLocalExclusive }).ToList();
    }

    /// <summary>Punches grouped per employee, ready for the attendance sheet builder.</summary>
    public IReadOnlyDictionary<string, List<DateTime>> GetPunchTimesByEmployee(DateTime fromLocalInclusive, DateTime toLocalExclusive)
    {
        using var connection = Factory.Open();
        var rows = connection.Query<PunchTimeRow>(
            """
            SELECT COALESCE(p.EmployeeId, l.EmployeeId) AS EmployeeId, p.PunchTimeLocal AS PunchTimeLocal
              FROM Punches p
              LEFT JOIN PunchEmployeeLinks l ON l.PunchId = CAST(p.Id AS TEXT)
             WHERE COALESCE(p.EmployeeId, l.EmployeeId) IS NOT NULL
               AND p.PunchTimeLocal >= @fromLocalInclusive AND p.PunchTimeLocal < @toLocalExclusive
             ORDER BY p.PunchTimeLocal;
            """,
            new { fromLocalInclusive, toLocalExclusive });

        return rows
            .GroupBy(r => r.EmployeeId)
            .ToDictionary(g => g.Key, g => g.Select(r => r.PunchTimeLocal).ToList());
    }

    public int CountAll()
    {
        using var connection = Factory.Open();
        return connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Punches;");
    }

    public int CountInRange(DateTime fromLocalInclusive, DateTime toLocalExclusive)
    {
        using var connection = Factory.Open();
        return connection.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM Punches WHERE PunchTimeLocal >= @fromLocalInclusive AND PunchTimeLocal < @toLocalExclusive;",
            new { fromLocalInclusive, toLocalExclusive });
    }

    public int CountForDevice(string deviceId)
    {
        using var connection = Factory.Open();
        return connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Punches WHERE DeviceId = @deviceId;", new { deviceId });
    }

    public DateTime? GetLatestLocalTime(string deviceId)
    {
        using var connection = Factory.Open();
        return connection.ExecuteScalar<string?>(
            "SELECT MAX(PunchTimeLocal) FROM Punches WHERE DeviceId = @deviceId;",
            new { deviceId }) is { } value && DateTime.TryParse(value, out var parsed)
            ? parsed
            : null;
    }

    /// <summary>Distinct PINs present in raw logs that neither the punch nor a link resolves.</summary>
    public IReadOnlyList<string> GetUnresolvedPins()
    {
        using var connection = Factory.Open();
        return connection.Query<string>(
            """
            SELECT DISTINCT p.DevicePin
              FROM Punches p
             WHERE p.EmployeeId IS NULL
               AND NOT EXISTS (SELECT 1 FROM PunchEmployeeLinks l WHERE l.PunchId = CAST(p.Id AS TEXT))
             ORDER BY p.DevicePin;
            """).ToList();
    }

    private sealed class PunchTimeRow
    {
        public string EmployeeId { get; set; } = string.Empty;
        public DateTime PunchTimeLocal { get; set; }
    }
}
