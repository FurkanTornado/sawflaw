-- G08: location source, candidate snapshot freshness, rescore jobs, observation provenance, and linked road issue.

ALTER TABLE submissions
    ADD COLUMN location_source text NULL,
    ADD COLUMN linked_road_issue_id uuid NULL REFERENCES road_issues(id);

ALTER TABLE submissions
    ADD CONSTRAINT ck_submissions_location_source
        CHECK (location_source IS NULL OR location_source IN ('gps', 'exif', 'pin'));

ALTER TABLE observations
    ADD COLUMN submission_id uuid NULL REFERENCES submissions(id),
    ADD COLUMN observation_kind text NOT NULL DEFAULT 'photoless';

ALTER TABLE observations
    ADD CONSTRAINT ck_observations_kind
        CHECK (observation_kind IN ('initial-report', 'photo-match', 'photoless'));

ALTER TABLE match_candidate_lists
    ADD COLUMN media_version integer NOT NULL DEFAULT 1,
    ADD COLUMN snapshot_fingerprint text NOT NULL DEFAULT '',
    ADD COLUMN search_radius_m double precision NULL,
    ADD COLUMN policy_version text NULL;

ALTER TABLE match_candidate_lists
    ADD CONSTRAINT ck_match_candidate_lists_media_version
        CHECK (media_version > 0),
    ADD CONSTRAINT ck_match_candidate_lists_radius
        CHECK (search_radius_m IS NULL OR search_radius_m > 0);

ALTER TABLE match_candidates
    ADD COLUMN road_issue_version bigint NOT NULL DEFAULT 1,
    ADD COLUMN distance_m double precision NULL;

ALTER TABLE match_candidates
    ADD CONSTRAINT ck_match_candidates_issue_version
        CHECK (road_issue_version > 0),
    ADD CONSTRAINT ck_match_candidates_distance
        CHECK (distance_m IS NULL OR distance_m >= 0);

ALTER TABLE jobs
    ADD COLUMN job_kind text NOT NULL DEFAULT 'analyze',
    ADD COLUMN target_list_version integer NULL;

ALTER TABLE jobs
    ADD CONSTRAINT ck_jobs_kind
        CHECK (job_kind IN ('analyze', 'rescore')),
    ADD CONSTRAINT ck_jobs_target_list_version
        CHECK (target_list_version IS NULL OR target_list_version > 0);

DROP INDEX IF EXISTS uq_jobs_submission_media_version;

CREATE UNIQUE INDEX uq_jobs_analyze_submission_media_version
    ON jobs(submission_id, media_version)
    WHERE job_kind = 'analyze';

CREATE UNIQUE INDEX uq_jobs_active_rescore_submission_media_version
    ON jobs(submission_id, media_version)
    WHERE job_kind = 'rescore' AND status IN ('Queued', 'Processing');

CREATE INDEX ix_observations_road_issue
    ON observations(road_issue_id);
