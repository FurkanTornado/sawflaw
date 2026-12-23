ALTER TABLE submissions ADD COLUMN rephoto_requested boolean NOT NULL DEFAULT false;
ALTER TABLE review_actions ADD COLUMN request_hash text NULL;
ALTER TABLE observations ADD COLUMN independently_confirmed boolean NOT NULL DEFAULT false;
UPDATE observations SET independently_confirmed = true WHERE observation_kind = 'photoless';
CREATE TABLE observation_submission_sources (
    observation_id uuid NOT NULL REFERENCES observations(id) ON DELETE CASCADE,
    submission_id uuid NOT NULL REFERENCES submissions(id),
    PRIMARY KEY (observation_id, submission_id)
);
INSERT INTO observation_submission_sources(observation_id, submission_id)
SELECT id, submission_id FROM observations WHERE submission_id IS NOT NULL;
CREATE TABLE admin_commands (
    admin_id uuid NOT NULL REFERENCES users(id),
    key text NOT NULL,
    request_hash text NOT NULL,
    response jsonb NOT NULL,
    PRIMARY KEY (admin_id, key)
);
CREATE TABLE rephoto_uploads (
    submission_id uuid NOT NULL REFERENCES submissions(id),
    key text NOT NULL,
    request_hash text NOT NULL,
    media_version integer NOT NULL,
    job_id uuid NOT NULL REFERENCES jobs(id),
    PRIMARY KEY (submission_id, key)
);
