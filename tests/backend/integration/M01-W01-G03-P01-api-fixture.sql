\set ON_ERROR_STOP on
INSERT INTO submissions(id, owner_user_id, idempotency_key, processing_status, current_media_version)
SELECT '10101010-1010-4010-8010-101010101010', id, 'g03-api-submission-1', 'Succeeded', 1
FROM users WHERE email_normalized = 'M01-G03-OWNER@EXAMPLE.TEST';

INSERT INTO road_issues(id, created_from_submission_id, location)
VALUES
('20202020-2020-4020-8020-202020202020', '10101010-1010-4010-8010-101010101010', ST_SetSRID(ST_MakePoint(29.0, 41.0), 4326)::geography),
('30303030-3030-4030-8030-303030303030', NULL, ST_SetSRID(ST_MakePoint(29.1, 41.1), 4326)::geography);

INSERT INTO reports(id, road_issue_id, version, visibility, location, published_at)
VALUES
('40404040-4040-4040-8040-404040404040', '20202020-2020-4020-8020-202020202020', 1, 'public', ST_SetSRID(ST_MakePoint(29.0, 41.0), 4326)::geography, now()),
('50505050-5050-4050-8050-505050505050', '30303030-3030-4030-8030-303030303030', 1, 'private', ST_SetSRID(ST_MakePoint(29.1, 41.1), 4326)::geography, NULL);

INSERT INTO user_roles(user_id, role_name)
SELECT id, 'admin' FROM users WHERE email_normalized = 'M01-G03-ADMIN@EXAMPLE.TEST';

-- Public reports require an explicitly approved, synthetic crop.
INSERT INTO media_assets(id, submission_id, version, kind, visibility, storage_key, sha256)
VALUES ('60606060-6060-4060-8060-606060606060', '10101010-1010-4010-8010-101010101010',
        1, 'public-crop', 'public-approved', 'synthetic/g03-crop.png', 'synthetic-fixture');
UPDATE reports SET safe_media_asset_id='60606060-6060-4060-8060-606060606060'
WHERE id='40404040-4040-4040-8040-404040404040';
