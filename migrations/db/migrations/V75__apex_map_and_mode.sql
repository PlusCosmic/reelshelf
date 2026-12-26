-- Promote Apex Legends map and mode from Gemini Decisions raw_response into first-class columns on
-- legend_detection_run and legend_detection_label, and backfill existing succeeded Gemini Decisions runs.
-- Every added column is nullable (or defaults to now() for legend_labelled_at) so already-running API containers
-- keep working cleanly during a zero-downtime rollout.

ALTER TABLE legend_detection_run
    ADD COLUMN IF NOT EXISTS apex_map text,
    ADD COLUMN IF NOT EXISTS apex_map_confidence real,
    ADD COLUMN IF NOT EXISTS apex_mode text,
    ADD COLUMN IF NOT EXISTS apex_mode_confidence real;

-- Backfill existing succeeded Gemini Decisions runs whose raw_response already recorded apex_map / apex_mode.
WITH extracted AS (
    SELECT id,
           raw_response::jsonb -> 'answers' -> 'apex_map' AS map_answer,
           raw_response::jsonb -> 'answers' -> 'apex_mode' AS mode_answer
    FROM legend_detection_run
    WHERE status = 'succeeded'
      AND provider IN ('gemini-decisions-video', 'gemini-decisions-hybrid')
      AND raw_response IS NOT NULL
      AND left(ltrim(raw_response), 1) = '{'
      AND apex_map IS NULL
      AND apex_mode IS NULL
),
normalized AS (
    SELECT id,
           CASE
               WHEN map_answer ->> 'type' = 'choice'
                AND lower(trim(map_answer ->> 'choice')) IN (
                    'kings_canyon', 'worlds_edge', 'olympus', 'storm_point', 'broken_moon',
                    'e_district', 'firing_range', 'mixtape_or_other', 'unknown')
               THEN lower(trim(map_answer ->> 'choice'))
           END AS parsed_map,
           COALESCE(
               NULLIF(map_answer -> 'probabilities' ->> (map_answer ->> 'choice'), '')::real,
               NULLIF(map_answer ->> 'confidence', '')::real
           ) AS parsed_map_confidence,
           CASE
               WHEN mode_answer ->> 'type' = 'choice'
                AND lower(trim(mode_answer ->> 'choice')) IN (
                    'battle_royale_ranked', 'battle_royale_pubs', 'mixtape_or_ltm',
                    'firing_range', 'lobby_or_menu', 'unknown')
               THEN lower(trim(mode_answer ->> 'choice'))
           END AS parsed_mode,
           COALESCE(
               NULLIF(mode_answer -> 'probabilities' ->> (mode_answer ->> 'choice'), '')::real,
               NULLIF(mode_answer ->> 'confidence', '')::real
           ) AS parsed_mode_confidence
    FROM extracted
)
UPDATE legend_detection_run run
SET apex_map = normalized.parsed_map,
    apex_map_confidence = CASE WHEN normalized.parsed_map IS NOT NULL THEN normalized.parsed_map_confidence END,
    apex_mode = normalized.parsed_mode,
    apex_mode_confidence = CASE WHEN normalized.parsed_mode IS NOT NULL THEN normalized.parsed_mode_confidence END
FROM normalized
WHERE run.id = normalized.id
  AND (normalized.parsed_map IS NOT NULL OR normalized.parsed_mode IS NOT NULL);

-- Per-field confirmation timestamps on legend_detection_label let a clip's map or mode be labelled independently
-- of its legend (NULL = not yet labelled for that field; 'unknown' = explicitly labelled as unknown).
-- Add legend_labelled_at without a default first so existing rows are backfilled with their real labelled_at
-- instead of the migration timestamp, then set DEFAULT now() so inserts from older containers during rollout
-- still mark the legend as labelled. (During the brief rollout window, an old container updating a clip that a
-- new container already gave a map/mode-only row would leave legend_labelled_at NULL.)
ALTER TABLE legend_detection_label
    ADD COLUMN IF NOT EXISTS legend_labelled_at timestamptz,
    ADD COLUMN IF NOT EXISTS apex_map text,
    ADD COLUMN IF NOT EXISTS apex_map_labelled_at timestamptz,
    ADD COLUMN IF NOT EXISTS apex_mode text,
    ADD COLUMN IF NOT EXISTS apex_mode_labelled_at timestamptz;

UPDATE legend_detection_label
SET legend_labelled_at = labelled_at
WHERE legend_labelled_at IS NULL
  AND apex_map_labelled_at IS NULL
  AND apex_mode_labelled_at IS NULL;

ALTER TABLE legend_detection_label
    ALTER COLUMN legend_labelled_at SET DEFAULT now();
