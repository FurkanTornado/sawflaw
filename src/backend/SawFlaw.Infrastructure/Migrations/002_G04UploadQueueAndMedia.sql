ALTER TABLE submissions
    ADD COLUMN request_hash text NULL,
    ADD COLUMN capture_source text NULL;

ALTER TABLE submissions
    ADD CONSTRAINT ck_submissions_capture_source
        CHECK (capture_source IS NULL OR capture_source IN ('camera', 'gallery'));

ALTER TABLE media_assets
    ADD COLUMN content_type text NULL,
    ADD COLUMN width integer NULL,
    ADD COLUMN height integer NULL;

ALTER TABLE media_assets
    ADD CONSTRAINT ck_media_assets_content_type
        CHECK (content_type IS NULL OR content_type IN ('image/jpeg', 'image/png', 'image/webp')),
    ADD CONSTRAINT ck_media_assets_dimensions
        CHECK ((width IS NULL AND height IS NULL) OR (width > 0 AND height > 0));

ALTER TABLE jobs
    ADD COLUMN max_attempts integer NULL,
    ADD COLUMN last_error_code text NULL,
    ADD COLUMN last_error_message text NULL,
    ADD COLUMN started_at timestamptz NULL,
    ADD COLUMN finished_at timestamptz NULL;

ALTER TABLE jobs
    ADD CONSTRAINT ck_jobs_max_attempts
        CHECK (max_attempts IS NULL OR max_attempts > 0);

CREATE UNIQUE INDEX uq_jobs_submission_media_version
    ON jobs(submission_id, media_version);

CREATE INDEX ix_jobs_claimable
    ON jobs(status, available_at, created_at)
    WHERE status IN ('Queued', 'Processing');

-- Database-level guardrail enforcing at most one actively leased analysis job at a time.
CREATE UNIQUE INDEX uq_jobs_single_active_processing
    ON jobs((1))
    WHERE status = 'Processing';
