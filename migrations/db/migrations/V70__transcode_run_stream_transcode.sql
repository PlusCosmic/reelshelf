-- Streaming transcode: a dedicated worker starts encoding an in-progress multipart upload using S3 GetPart
-- as soon as the container header parts have landed, instead of waiting for the full upload to complete.
-- cover_ready_at records when thumbnail.jpg (frame 0) is uploaded so library cards get a cover image early,
-- before all six detection frames (thumbnails_ready_at) are extracted after encoding finishes.
ALTER TABLE transcode_run DROP CONSTRAINT IF EXISTS transcode_run_type_check;
ALTER TABLE transcode_run
    ADD CONSTRAINT transcode_run_type_check CHECK (type IN ('transcode', 'stream_transcode', 'thumbnails', 'trim', 'audio', 'fallback'));

ALTER TABLE transcode_run
    ADD COLUMN IF NOT EXISTS cover_ready_at timestamptz;

-- A clip has at most one active streaming transcode at a time, so repeated triggers from the uploader are idempotent.
CREATE UNIQUE INDEX IF NOT EXISTS transcode_run_active_stream_transcode_key
    ON transcode_run (clip_id)
    WHERE type = 'stream_transcode' AND status IN ('pending', 'running');
