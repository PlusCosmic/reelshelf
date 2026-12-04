-- Each clip creation's billable seconds for the plan's 30-day fair use limit.
-- DEFAULT 0 keeps older API containers inserting (owner_id, clip_id) working during zero-downtime rollout.
ALTER TABLE clip_creation
    ADD COLUMN IF NOT EXISTS length_seconds integer NOT NULL DEFAULT 0;

-- Backfill recent creations from their clip row (with the 10 s per-clip floor), falling back to 60 s for creations
-- whose clip was already deleted.
UPDATE clip_creation cc
SET length_seconds = COALESCE(
    (SELECT GREATEST(COALESCE(c.length, 60), 10) FROM clip c WHERE c.id = cc.clip_id),
    60)
WHERE cc.length_seconds = 0;
