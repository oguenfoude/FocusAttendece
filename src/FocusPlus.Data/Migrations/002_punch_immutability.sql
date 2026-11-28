-- 002 — punch immutability on the upgrade path.
-- Files created by an early 001 build may predate the immutability triggers, so a v1
-- database could accept UPDATE/DELETE on Punches. Re-declare the exact triggers from
-- 001_initial.sql here instead of editing history: databases at version >= 2 already
-- have them, and new ones get them from both scripts. CREATE TRIGGER IF NOT EXISTS
-- makes this script safe to run repeatedly.

CREATE TRIGGER IF NOT EXISTS TR_Punches_NoUpdate
BEFORE UPDATE ON Punches
BEGIN
    SELECT RAISE(ABORT, 'punches.immutable');
END;

CREATE TRIGGER IF NOT EXISTS TR_Punches_NoDelete
BEFORE DELETE ON Punches
BEGIN
    SELECT RAISE(ABORT, 'punches.immutable');
END;
