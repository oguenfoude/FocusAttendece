-- 003 — resolve punches that arrived before their employee record existed.
-- Punches remain insert-only (the 001/002 immutability triggers are untouched), so an
-- unlinked scan cannot be rewritten when the employee is later imported. Instead this
-- side table records the resolution, and readers use
-- COALESCE(Punches.EmployeeId, PunchEmployeeLinks.EmployeeId) as the effective employee.
-- INSERT OR IGNORE keeps re-application and duplicate PIN matches safe.

CREATE TABLE IF NOT EXISTS PunchEmployeeLinks (
    PunchId       TEXT PRIMARY KEY NOT NULL REFERENCES Punches(Id),
    EmployeeId    TEXT NOT NULL REFERENCES Employees(Id),
    ResolvedBy    TEXT NOT NULL,
    ResolvedAtUtc TEXT NOT NULL
);

CREATE INDEX IF NOT EXISTS IX_PunchEmployeeLinks_Employee ON PunchEmployeeLinks(EmployeeId);

-- Backfill the gap that already exists on disks upgraded from v1/v2: link unlinked
-- punches to an employee whose PIN is already present. Employee choice matches
-- PunchRepository.InsertBatch (active first, then oldest record).
INSERT OR IGNORE INTO PunchEmployeeLinks (PunchId, EmployeeId, ResolvedBy, ResolvedAtUtc)
SELECT CAST(p.Id AS TEXT),
       (SELECT e.Id
          FROM Employees e
         WHERE e.DevicePin = p.DevicePin
         ORDER BY e.IsArchived, e.CreatedAtUtc
         LIMIT 1),
       'migration-003',
       strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
  FROM Punches p
 WHERE p.EmployeeId IS NULL
   AND p.DevicePin IS NOT NULL
   AND p.DevicePin <> ''
   AND EXISTS (SELECT 1 FROM Employees e WHERE e.DevicePin = p.DevicePin);

-- An employee imported (or re-pinned) after a scan was stored resolves that scan here.
CREATE TRIGGER IF NOT EXISTS TR_Employees_LinkPunches_Insert
AFTER INSERT ON Employees
WHEN NEW.DevicePin IS NOT NULL AND NEW.DevicePin <> ''
BEGIN
    INSERT OR IGNORE INTO PunchEmployeeLinks (PunchId, EmployeeId, ResolvedBy, ResolvedAtUtc)
    SELECT CAST(p.Id AS TEXT), NEW.Id, 'employee-import', strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
      FROM Punches p
     WHERE p.EmployeeId IS NULL
       AND p.DevicePin = NEW.DevicePin
       AND NOT EXISTS (SELECT 1 FROM PunchEmployeeLinks l WHERE l.PunchId = CAST(p.Id AS TEXT));
END;

CREATE TRIGGER IF NOT EXISTS TR_Employees_LinkPunches_UpdatePin
AFTER UPDATE OF DevicePin ON Employees
WHEN NEW.DevicePin IS NOT NULL AND NEW.DevicePin <> ''
BEGIN
    INSERT OR IGNORE INTO PunchEmployeeLinks (PunchId, EmployeeId, ResolvedBy, ResolvedAtUtc)
    SELECT CAST(p.Id AS TEXT), NEW.Id, 'employee-repin', strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
      FROM Punches p
     WHERE p.EmployeeId IS NULL
       AND p.DevicePin = NEW.DevicePin
       AND NOT EXISTS (SELECT 1 FROM PunchEmployeeLinks l WHERE l.PunchId = CAST(p.Id AS TEXT));
END;
