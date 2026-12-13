\set ON_ERROR_STOP on
BEGIN;

INSERT INTO users(id, email, email_normalized, password_hash) VALUES
('11111111-1111-4111-8111-111111111111', 'contract-a@example.test', 'CONTRACT-A@EXAMPLE.TEST', 'synthetic-only'),
('22222222-2222-4222-8222-222222222222', 'contract-b@example.test', 'CONTRACT-B@EXAMPLE.TEST', 'synthetic-only');
INSERT INTO user_roles(user_id, role_name) VALUES
('11111111-1111-4111-8111-111111111111', 'user'),
('22222222-2222-4222-8222-222222222222', 'admin');

INSERT INTO submissions(id, owner_user_id, idempotency_key, current_media_version, processing_status)
VALUES ('33333333-3333-4333-8333-333333333333', '11111111-1111-4111-8111-111111111111', 'contract-submission-1', 1, 'Queued');
INSERT INTO media_assets(id, submission_id, version, kind, visibility, storage_key, sha256)
VALUES ('44444444-4444-4444-8444-444444444444', '33333333-3333-4333-8333-333333333333', 1, 'original', 'private', 'synthetic/contract-original', repeat('a', 64));
INSERT INTO media_assets(id, submission_id, version, kind, visibility, storage_key, sha256)
VALUES ('16161616-1616-4616-8616-161616161616', '33333333-3333-4333-8333-333333333333', 2, 'original', 'private', 'synthetic/contract-original-v2', repeat('b', 64));
INSERT INTO analysis_runs(id, submission_id, media_version, attempt, processing_status)
VALUES ('55555555-5555-4555-8555-555555555555', '33333333-3333-4333-8333-333333333333', 1, 1, 'Queued');
INSERT INTO detections(id, analysis_run_id, detection_index, confidence, x, y, width, height)
VALUES ('66666666-6666-4666-8666-666666666666', '55555555-5555-4555-8555-555555555555', 0, 0.5, 0.2, 0.3, 0.1, 0.1);
INSERT INTO road_issues(id, created_from_submission_id, location)
VALUES ('77777777-7777-4777-8777-777777777777', '33333333-3333-4333-8333-333333333333', ST_SetSRID(ST_MakePoint(29.0, 41.0), 4326)::geography);
INSERT INTO reports(id, road_issue_id, version, visibility, location, published_at)
VALUES ('88888888-8888-4888-8888-888888888888', '77777777-7777-4777-8777-777777777777', 1, 'public', ST_SetSRID(ST_MakePoint(29.0, 41.0), 4326)::geography, now());
INSERT INTO observations(id, road_issue_id, user_id, idempotency_key, location, measured_at, accuracy_m)
VALUES ('99999999-9999-4999-8999-999999999999', '77777777-7777-4777-8777-777777777777', '11111111-1111-4111-8111-111111111111', 'contract-observation-1', ST_SetSRID(ST_MakePoint(29.0, 41.0), 4326)::geography, now(), 3);
INSERT INTO match_candidate_lists(id, submission_id, list_version)
VALUES ('aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', '33333333-3333-4333-8333-333333333333', 1);
INSERT INTO match_candidate_lists(id, submission_id, list_version)
VALUES ('17171717-1717-4717-8717-171717171717', '33333333-3333-4333-8333-333333333333', 2);
INSERT INTO match_candidates(id, submission_id, list_version, road_issue_id, position) VALUES
('bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb', '33333333-3333-4333-8333-333333333333', 1, '77777777-7777-4777-8777-777777777777', 1);
INSERT INTO match_decisions(id, submission_id, candidate_list_version, user_id, idempotency_key, selected_road_issue_id, decision_kind)
VALUES ('cccccccc-cccc-4ccc-8ccc-cccccccccccc', '33333333-3333-4333-8333-333333333333', 1, '11111111-1111-4111-8111-111111111111', 'contract-decision-1', '77777777-7777-4777-8777-777777777777', 'selected');
INSERT INTO jobs(id, submission_id, media_version, idempotency_key, status)
VALUES ('dddddddd-dddd-4ddd-8ddd-dddddddddddd', '33333333-3333-4333-8333-333333333333', 1, 'contract-job-1', 'Queued');
INSERT INTO outbox_events(id, event_key, event_type, aggregate_type, aggregate_id)
VALUES ('eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee', 'contract-event-1', 'analysis-result', 'Submission', '33333333-3333-4333-8333-333333333333');
INSERT INTO notifications(id, user_id, source_event_id, kind)
VALUES ('ffffffff-ffff-4fff-8fff-ffffffffffff', '11111111-1111-4111-8111-111111111111', 'eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee', 'analysis-result');
INSERT INTO review_actions(id, admin_user_id, submission_id, idempotency_key, action)
VALUES ('abababab-abab-4bab-8bab-abababababab', '22222222-2222-4222-8222-222222222222', '33333333-3333-4333-8333-333333333333', 'contract-review-1', 'approve');
INSERT INTO audit_logs(id, event_key, actor_user_id, entity_type, entity_id, action)
VALUES ('26262626-2626-4626-8626-262626262626', 'contract-audit-1', '22222222-2222-4222-8222-222222222222', 'Submission', '33333333-3333-4333-8333-333333333333', 'approve');

DO $$
BEGIN
    BEGIN
        INSERT INTO users(id, email, email_normalized, password_hash)
        VALUES ('12121212-1212-4212-8212-121212121212', 'CONTRACT-A@example.test', 'CONTRACT-A@EXAMPLE.TEST', 'synthetic-only');
        RAISE EXCEPTION 'email uniqueness constraint did not fire';
    EXCEPTION WHEN unique_violation THEN
        RAISE NOTICE 'PASS case-insensitive email uniqueness';
    END;
    BEGIN
        INSERT INTO observations(id, road_issue_id, user_id, idempotency_key, location, measured_at, accuracy_m)
        VALUES ('13131313-1313-4313-8313-131313131313', '77777777-7777-4777-8777-777777777777', '11111111-1111-4111-8111-111111111111', 'contract-observation-2', ST_SetSRID(ST_MakePoint(29.0, 41.0), 4326)::geography, now(), 3);
        RAISE EXCEPTION 'user/issue uniqueness constraint did not fire';
    EXCEPTION WHEN unique_violation THEN
        RAISE NOTICE 'PASS one observation per user/road issue';
    END;
    BEGIN
        INSERT INTO jobs(id, submission_id, media_version, idempotency_key, status)
        VALUES ('14141414-1414-4414-8414-141414141414', '33333333-3333-4333-8333-333333333333', 1, 'contract-job-1', 'Queued');
        RAISE EXCEPTION 'job idempotency constraint did not fire';
    EXCEPTION WHEN unique_violation THEN
        RAISE NOTICE 'PASS job idempotency key';
    END;
    BEGIN
        INSERT INTO match_candidates(id, submission_id, list_version, road_issue_id, position) VALUES
        ('15151515-1515-4515-8515-151515151515', '33333333-3333-4333-8333-333333333333', 1, '77777777-7777-4777-8777-777777777777', 4);
        RAISE EXCEPTION 'candidate list maximum constraint did not fire';
    EXCEPTION WHEN check_violation THEN
        RAISE NOTICE 'PASS candidate list maximum of three';
    END;
    BEGIN
        INSERT INTO media_assets(id, submission_id, version, kind, visibility, storage_key, sha256)
        VALUES ('18181818-1818-4818-8818-181818181818', '33333333-3333-4333-8333-333333333333', 1, 'original', 'private', 'synthetic/duplicate-original', repeat('c', 64));
        RAISE EXCEPTION 'media version uniqueness constraint did not fire';
    EXCEPTION WHEN unique_violation THEN
        RAISE NOTICE 'PASS media version uniqueness';
    END;
    BEGIN
        INSERT INTO match_candidate_lists(id, submission_id, list_version)
        VALUES ('19191919-1919-4919-8919-191919191919', '33333333-3333-4333-8333-333333333333', 1);
        RAISE EXCEPTION 'candidate list version uniqueness constraint did not fire';
    EXCEPTION WHEN unique_violation THEN
        RAISE NOTICE 'PASS candidate list version uniqueness';
    END;
    BEGIN
        INSERT INTO outbox_events(id, event_key, event_type, aggregate_type, aggregate_id)
        VALUES ('21212121-2121-4212-8212-212121212121', 'contract-event-1', 'analysis-result', 'Submission', '33333333-3333-4333-8333-333333333333');
        RAISE EXCEPTION 'outbox event uniqueness constraint did not fire';
    EXCEPTION WHEN unique_violation THEN
        RAISE NOTICE 'PASS outbox logical event uniqueness';
    END;
    BEGIN
        INSERT INTO notifications(id, user_id, source_event_id, kind)
        VALUES ('23232323-2323-4323-8323-232323232323', '11111111-1111-4111-8111-111111111111', 'eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee', 'analysis-result');
        RAISE EXCEPTION 'notification uniqueness constraint did not fire';
    EXCEPTION WHEN unique_violation THEN
        RAISE NOTICE 'PASS one notification per user/logical event';
    END;
    BEGIN
        INSERT INTO submissions(id, owner_user_id, idempotency_key)
        VALUES ('24242424-2424-4424-8424-242424242424', '11111111-1111-4111-8111-111111111111', 'contract-submission-1');
        RAISE EXCEPTION 'submission idempotency constraint did not fire';
    EXCEPTION WHEN unique_violation THEN
        RAISE NOTICE 'PASS submission idempotency key';
    END;
    BEGIN
        INSERT INTO reports(id, road_issue_id, version, visibility, location, published_at)
        VALUES ('25252525-2525-4525-8525-252525252525', '77777777-7777-4777-8777-777777777777', 2, 'public', ST_SetSRID(ST_MakePoint(29.0, 41.0), 4326)::geography, now());
        RAISE EXCEPTION 'one-current-report constraint did not fire';
    EXCEPTION WHEN unique_violation THEN
        RAISE NOTICE 'PASS one current report per road issue';
    END;
    BEGIN
        INSERT INTO review_actions(id, admin_user_id, submission_id, idempotency_key, action)
        VALUES ('27272727-2727-4727-8727-272727272727', '22222222-2222-4222-8222-222222222222', '33333333-3333-4333-8333-333333333333', 'contract-review-1', 'approve');
        RAISE EXCEPTION 'review action idempotency constraint did not fire';
    EXCEPTION WHEN unique_violation THEN
        RAISE NOTICE 'PASS review action idempotency key';
    END;
    BEGIN
        INSERT INTO audit_logs(id, event_key, actor_user_id, entity_type, entity_id, action)
        VALUES ('28282828-2828-4828-8828-282828282828', 'contract-audit-1', '22222222-2222-4222-8222-222222222222', 'Submission', '33333333-3333-4333-8333-333333333333', 'approve');
        RAISE EXCEPTION 'audit logical event uniqueness constraint did not fire';
    EXCEPTION WHEN unique_violation THEN
        RAISE NOTICE 'PASS audit logical event uniqueness';
    END;
    BEGIN
        INSERT INTO analysis_runs(id, submission_id, media_version, attempt, processing_status)
        VALUES ('29292929-2929-4929-8929-292929292929', '33333333-3333-4333-8333-333333333333', 1, 1, 'Queued');
        RAISE EXCEPTION 'analysis attempt uniqueness constraint did not fire';
    EXCEPTION WHEN unique_violation THEN
        RAISE NOTICE 'PASS analysis attempt uniqueness';
    END;
    IF (SELECT count(*) FROM media_assets WHERE submission_id = '33333333-3333-4333-8333-333333333333') <> 2 THEN
        RAISE EXCEPTION 'media version history was not preserved';
    END IF;
    IF (SELECT count(*) FROM match_candidate_lists WHERE submission_id = '33333333-3333-4333-8333-333333333333') <> 2 THEN
        RAISE EXCEPTION 'candidate list version history was not preserved';
    END IF;
    RAISE NOTICE 'PASS media and candidate list versions remain distinct';
END $$;

ROLLBACK;
