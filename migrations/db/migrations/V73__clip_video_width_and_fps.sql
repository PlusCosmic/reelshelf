-- The playable video's width and rounded frame rate, beside video_height, so players can ask the device whether it
-- decodes the clip at its real size and rate, and the fallback counter can bucket by frame rate. Both nullable: the
-- running API doesn't write them, and clips encoded before workers reported fps get it from the opt-in metadata
-- backfill (Transcoding:MetadataBackfill), which probes them over the media domain.
ALTER TABLE clip
    ADD COLUMN IF NOT EXISTS video_width integer,
    ADD COLUMN IF NOT EXISTS video_fps integer;

DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'clip_video_width_check' AND conrelid = 'clip'::regclass) THEN
        ALTER TABLE clip ADD CONSTRAINT clip_video_width_check CHECK (video_width IS NULL OR video_width > 0);
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'clip_video_fps_check' AND conrelid = 'clip'::regclass) THEN
        ALTER TABLE clip ADD CONSTRAINT clip_video_fps_check CHECK (video_fps IS NULL OR video_fps > 0);
    END IF;
END
$$;

-- Width from the latest succeeded run that produced the clip's current version (workers have always reported it in
-- output.outputs.width). Only plausible integers are read, so an odd report leaves the clip for the backfill.
UPDATE clip c
SET video_width = latest.width
FROM (
    SELECT DISTINCT ON (run.clip_id, run.video_version)
        run.clip_id,
        run.video_version,
        (run.output -> 'outputs' ->> 'width')::integer AS width
    FROM transcode_run run
    WHERE run.status = 'succeeded'
      AND run.output -> 'outputs' ->> 'width' ~ '^[1-9][0-9]{0,4}$'
    ORDER BY run.clip_id, run.video_version, run.finished_at DESC NULLS LAST
) latest
WHERE latest.clip_id = c.id
  AND latest.video_version = c.video_version
  AND c.video_width IS NULL
  AND latest.width <= 15360;
