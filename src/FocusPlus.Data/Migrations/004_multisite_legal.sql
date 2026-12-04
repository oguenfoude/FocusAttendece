-- 004 — multi-site metadata and Algerian legal baseline.
-- CreatedAtUtc ordering promotes the original OPGI site to the single main site.

ALTER TABLE Sites ADD COLUMN CountryCode TEXT NOT NULL DEFAULT 'DZ';
ALTER TABLE Sites ADD COLUMN City TEXT NULL;
ALTER TABLE Sites ADD COLUMN WilayaCode TEXT NULL;
ALTER TABLE Sites ADD COLUMN SiteType INTEGER NOT NULL DEFAULT 1;
ALTER TABLE Sites ADD COLUMN ParentSiteId TEXT NULL;
CREATE INDEX IF NOT EXISTS IX_Sites_Geo ON Sites(CountryCode, WilayaCode, City);
CREATE UNIQUE INDEX IF NOT EXISTS UX_Sites_SingleMain ON Sites(SiteType) WHERE SiteType = 0 AND IsArchived = 0;
UPDATE Sites SET SiteType = 0, City = COALESCE(City, 'M''Sila'), WilayaCode = COALESCE(WilayaCode, '28')
 WHERE Id = (SELECT Id FROM Sites ORDER BY CreatedAtUtc LIMIT 1);

ALTER TABLE Employees ADD COLUMN FormerMatricule TEXT NULL;

CREATE TABLE IF NOT EXISTS LegalProfiles (
    Id                             TEXT PRIMARY KEY NOT NULL,
    CountryCode                    TEXT NOT NULL,
    WeeklyHoursLimit               REAL NOT NULL,
    DailyHoursLimit                REAL NOT NULL,
    OvertimeMinMultiplier          REAL NOT NULL,
    NightMultiplier                REAL NOT NULL,
    HolidayMultiplier              REAL NOT NULL,
    RestDayMultiplier              REAL NOT NULL,
    CompensatoryRestRatio          REAL NOT NULL,
    WeeklyRestDay                  INTEGER NOT NULL,
    AnnualLeaveDaysPerMonth        REAL NOT NULL,
    MaxAnnualLeaveDays             REAL NOT NULL,
    OvertimeCapPercent             REAL NOT NULL,
    MinRestBetweenShiftsHours      REAL NOT NULL,
    NightStartMin                  INTEGER NOT NULL,
    NightEndMin                    INTEGER NOT NULL,
    RawPunchRetentionMonths        INTEGER NOT NULL,
    BiometricRetentionDaysAfterExit INTEGER NOT NULL,
    AnpdpDeclarationRef            TEXT NULL,
    AnpdpDeclaredAtUtc             TEXT NULL,
    DpoName                        TEXT NULL,
    DpoContact                     TEXT NULL,
    UpdatedAtUtc                   TEXT NOT NULL,
    UpdatedBy                      TEXT NULL
);

CREATE TABLE IF NOT EXISTS PublicHolidays (
    Id                TEXT PRIMARY KEY NOT NULL,
    CountryCode       TEXT NOT NULL,
    NameAr            TEXT NOT NULL,
    NameFr            TEXT NOT NULL,
    HolidayDate       TEXT NOT NULL,
    IsRecurringYearly INTEGER NOT NULL DEFAULT 1,
    IsPaid            INTEGER NOT NULL DEFAULT 1,
    CreatedAtUtc      TEXT NOT NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS UX_PublicHolidays_Date ON PublicHolidays(CountryCode, HolidayDate);

CREATE TABLE IF NOT EXISTS SiteImports (
    Id             TEXT PRIMARY KEY NOT NULL,
    PackageId      TEXT NOT NULL,
    SourceSiteCode TEXT NOT NULL,
    SourceSiteName TEXT NOT NULL,
    SourceCountry  TEXT NOT NULL,
    SourceCity     TEXT NULL,
    ImportedAtUtc  TEXT NOT NULL,
    ImportedBy     TEXT NOT NULL,
    CountsJson     TEXT NOT NULL,
    PackageSha256  TEXT NOT NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS UX_SiteImports_Package ON SiteImports(PackageId);

-- Consolidation imports: a branch terminal belongs to a site and is stored disabled. Imported rows
-- are excluded from the live endpoint uniqueness rule so several branches may share an empty IP.
ALTER TABLE Devices ADD COLUMN SiteId TEXT NULL REFERENCES Sites(Id);
ALTER TABLE Devices ADD COLUMN IsImported INTEGER NOT NULL DEFAULT 0;
DROP INDEX IF EXISTS UX_Devices_Endpoint;
CREATE UNIQUE INDEX IF NOT EXISTS UX_Devices_Endpoint ON Devices(IpAddress, Port) WHERE IsArchived = 0 AND IsImported = 0;
CREATE INDEX IF NOT EXISTS IX_Devices_Site ON Devices(SiteId);
UPDATE Devices SET SiteId = (SELECT Id FROM Sites ORDER BY CreatedAtUtc LIMIT 1) WHERE SiteId IS NULL;
