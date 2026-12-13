CREATE EXTENSION IF NOT EXISTS postgis;

CREATE TABLE roles (
    name text PRIMARY KEY,
    created_at timestamptz NOT NULL DEFAULT now()
);

INSERT INTO roles(name) VALUES ('user'), ('admin') ON CONFLICT (name) DO NOTHING;

CREATE TABLE users (
    id uuid PRIMARY KEY,
    email text NOT NULL,
    email_normalized text NOT NULL UNIQUE,
    password_hash text NOT NULL,
    is_active boolean NOT NULL DEFAULT true,
    created_at timestamptz NOT NULL DEFAULT now(),
    disabled_at timestamptz NULL,
    CONSTRAINT ck_users_email_nonempty CHECK (length(email_normalized) > 0)
);

CREATE TABLE user_roles (
    user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    role_name text NOT NULL REFERENCES roles(name),
    granted_at timestamptz NOT NULL DEFAULT now(),
    granted_by uuid NULL REFERENCES users(id),
    PRIMARY KEY (user_id, role_name)
);

CREATE TABLE submissions (
    id uuid PRIMARY KEY,
    owner_user_id uuid NOT NULL REFERENCES users(id),
    idempotency_key text NOT NULL,
    processing_status text NOT NULL DEFAULT 'Queued',
    publication_status text NOT NULL DEFAULT 'Pending',
    match_status text NOT NULL DEFAULT 'NotChecked',
    current_media_version integer NOT NULL DEFAULT 0,
    candidate_list_version integer NOT NULL DEFAULT 0,
    captured_at timestamptz NULL,
    measured_at timestamptz NULL,
    location geography(Point, 4326) NULL,
    location_accuracy_m double precision NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT uq_submissions_owner_idempotency UNIQUE (owner_user_id, idempotency_key),
    CONSTRAINT ck_submissions_processing_status CHECK (processing_status IN ('Queued','Processing','Succeeded','Failed')),
    CONSTRAINT ck_submissions_publication_status CHECK (publication_status IN ('Pending','Review','Published','Rejected')),
    CONSTRAINT ck_submissions_match_status CHECK (match_status IN ('NotChecked','NoCandidate','CandidateFound','AwaitingUser','LinkedExisting','ConfirmedDifferent','ManualReview')),
    CONSTRAINT ck_submissions_media_version CHECK (current_media_version >= 0),
    CONSTRAINT ck_submissions_candidate_version CHECK (candidate_list_version >= 0),
    CONSTRAINT ck_submissions_accuracy CHECK (location_accuracy_m IS NULL OR location_accuracy_m >= 0)
);

CREATE TABLE media_assets (
    id uuid PRIMARY KEY,
    submission_id uuid NOT NULL REFERENCES submissions(id),
    version integer NOT NULL,
    kind text NOT NULL CHECK (kind IN ('original','public-crop')),
    visibility text NOT NULL CHECK (visibility IN ('private','public-approved','blocked')),
    storage_key text NOT NULL UNIQUE,
    sha256 text NOT NULL,
    byte_length bigint NULL CHECK (byte_length IS NULL OR byte_length >= 0),
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (submission_id, version, kind),
    CHECK (version > 0)
);

CREATE TABLE analysis_runs (
    id uuid PRIMARY KEY,
    submission_id uuid NOT NULL REFERENCES submissions(id),
    media_version integer NOT NULL,
    attempt integer NOT NULL,
    processing_status text NOT NULL CHECK (processing_status IN ('Queued','Processing','Succeeded','Failed')),
    model_version text NULL,
    policy_version text NULL,
    started_at timestamptz NULL,
    finished_at timestamptz NULL,
    technical_error_code text NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (submission_id, media_version, attempt),
    CHECK (media_version > 0 AND attempt > 0)
);

CREATE TABLE detections (
    id uuid PRIMARY KEY,
    analysis_run_id uuid NOT NULL REFERENCES analysis_runs(id),
    detection_index integer NOT NULL,
    confidence double precision NOT NULL,
    x double precision NOT NULL,
    y double precision NOT NULL,
    width double precision NOT NULL,
    height double precision NOT NULL,
    is_primary boolean NOT NULL DEFAULT false,
    UNIQUE (analysis_run_id, detection_index),
    CHECK (detection_index >= 0),
    CHECK (confidence >= 0 AND confidence <= 1),
    CHECK (x >= 0 AND y >= 0 AND width > 0 AND height > 0)
);

CREATE TABLE road_issues (
    id uuid PRIMARY KEY,
    created_from_submission_id uuid NULL UNIQUE REFERENCES submissions(id),
    status text NOT NULL DEFAULT 'New' CHECK (status IN ('New','Investigating','Resolved','Archived')),
    version bigint NOT NULL DEFAULT 1 CHECK (version > 0),
    location geography(Point, 4326) NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    resolved_at timestamptz NULL
);
CREATE INDEX ix_road_issues_location ON road_issues USING gist (location);
CREATE INDEX ix_road_issues_status ON road_issues (status);

CREATE TABLE reports (
    id uuid PRIMARY KEY,
    road_issue_id uuid NOT NULL REFERENCES road_issues(id),
    version integer NOT NULL,
    is_current boolean NOT NULL DEFAULT true,
    visibility text NOT NULL CHECK (visibility IN ('private','public')),
    location geography(Point, 4326) NOT NULL,
    safe_media_asset_id uuid NULL REFERENCES media_assets(id),
    published_at timestamptz NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (road_issue_id, version),
    CHECK (version > 0),
    CHECK ((visibility = 'public' AND published_at IS NOT NULL) OR visibility = 'private')
);
CREATE UNIQUE INDEX uq_reports_one_current_per_issue ON reports(road_issue_id) WHERE is_current;
CREATE INDEX ix_reports_public_location ON reports USING gist (location) WHERE visibility = 'public' AND is_current;

CREATE TABLE observations (
    id uuid PRIMARY KEY,
    road_issue_id uuid NOT NULL REFERENCES road_issues(id),
    user_id uuid NOT NULL REFERENCES users(id),
    idempotency_key text NOT NULL,
    location geography(Point, 4326) NOT NULL,
    measured_at timestamptz NOT NULL,
    accuracy_m double precision NOT NULL CHECK (accuracy_m >= 0),
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (road_issue_id, user_id),
    UNIQUE (user_id, idempotency_key)
);

CREATE TABLE match_candidate_lists (
    id uuid PRIMARY KEY,
    submission_id uuid NOT NULL REFERENCES submissions(id),
    list_version integer NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (submission_id, list_version),
    CHECK (list_version > 0)
);

CREATE TABLE match_candidates (
    id uuid PRIMARY KEY,
    submission_id uuid NOT NULL,
    list_version integer NOT NULL,
    road_issue_id uuid NOT NULL REFERENCES road_issues(id),
    position smallint NOT NULL CHECK (position BETWEEN 1 AND 3),
    score double precision NULL,
    score_policy_version text NULL,
    UNIQUE (submission_id, list_version, road_issue_id),
    UNIQUE (submission_id, list_version, position),
    FOREIGN KEY (submission_id, list_version) REFERENCES match_candidate_lists(submission_id, list_version)
);

CREATE TABLE match_decisions (
    id uuid PRIMARY KEY,
    submission_id uuid NOT NULL,
    candidate_list_version integer NOT NULL,
    user_id uuid NOT NULL REFERENCES users(id),
    idempotency_key text NOT NULL,
    selected_road_issue_id uuid NULL,
    decision_kind text NOT NULL CHECK (decision_kind IN ('selected','none')),
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (submission_id, candidate_list_version),
    UNIQUE (user_id, idempotency_key),
    FOREIGN KEY (submission_id, candidate_list_version) REFERENCES match_candidate_lists(submission_id, list_version),
    FOREIGN KEY (submission_id, candidate_list_version, selected_road_issue_id)
        REFERENCES match_candidates(submission_id, list_version, road_issue_id),
    CHECK ((decision_kind = 'selected' AND selected_road_issue_id IS NOT NULL) OR (decision_kind = 'none' AND selected_road_issue_id IS NULL))
);

CREATE TABLE jobs (
    id uuid PRIMARY KEY,
    submission_id uuid NOT NULL REFERENCES submissions(id),
    media_version integer NOT NULL,
    idempotency_key text NOT NULL UNIQUE,
    status text NOT NULL CHECK (status IN ('Queued','Processing','Succeeded','Failed')),
    attempt integer NOT NULL DEFAULT 0 CHECK (attempt >= 0),
    lease_owner text NULL,
    lease_expires_at timestamptz NULL,
    available_at timestamptz NOT NULL DEFAULT now(),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CHECK (media_version > 0)
);

CREATE TABLE outbox_events (
    id uuid PRIMARY KEY,
    event_key text NOT NULL UNIQUE,
    event_type text NOT NULL,
    aggregate_type text NOT NULL,
    aggregate_id uuid NOT NULL,
    payload jsonb NOT NULL DEFAULT '{}'::jsonb,
    occurred_at timestamptz NOT NULL DEFAULT now(),
    dispatched_at timestamptz NULL
);

CREATE TABLE notifications (
    id uuid PRIMARY KEY,
    user_id uuid NOT NULL REFERENCES users(id),
    source_event_id uuid NOT NULL REFERENCES outbox_events(id),
    kind text NOT NULL CHECK (kind IN ('analysis-result','match-request','retake-request')),
    created_at timestamptz NOT NULL DEFAULT now(),
    read_at timestamptz NULL,
    UNIQUE (user_id, source_event_id)
);

CREATE TABLE audit_logs (
    id uuid PRIMARY KEY,
    event_key text NOT NULL UNIQUE,
    actor_user_id uuid NULL REFERENCES users(id),
    entity_type text NOT NULL,
    entity_id uuid NOT NULL,
    action text NOT NULL,
    reason text NULL,
    before_state jsonb NULL,
    after_state jsonb NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_audit_logs_entity ON audit_logs(entity_type, entity_id, created_at);

CREATE TABLE review_actions (
    id uuid PRIMARY KEY,
    admin_user_id uuid NOT NULL REFERENCES users(id),
    submission_id uuid NOT NULL REFERENCES submissions(id),
    idempotency_key text NOT NULL,
    action text NOT NULL CHECK (action IN ('approve','reject','request-retake','change-location','separate','link','resolve')),
    reason text NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (admin_user_id, idempotency_key)
);
