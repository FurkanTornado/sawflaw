using System.Text.Json;
using SawFlaw.Application;
using SawFlaw.Domain;
using SawFlaw.Domain.Matching;
using SawFlaw.Infrastructure.Matching;
using Npgsql;
using NpgsqlTypes;

namespace SawFlaw.Infrastructure;

public sealed partial class PostgresSawFlawStore(NpgsqlDataSource dataSource, LocationPolicy locationPolicy) : ISawFlawStore
{
    private const int QueueClaimLockKey = 730041;
    // ADR-006: common transaction-scoped advisory lock for all final RoadIssue/matching writes.
    private const int FinalWriteLockKey = 730081;

    private readonly NearbyIssueQuery _nearbyQuery = new(locationPolicy);

    public async Task<RegistrationResult> RegisterAsync(NewUser user, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var id = Guid.NewGuid();

        await using (var insert = new NpgsqlCommand("""
            INSERT INTO users(id, email, email_normalized, password_hash)
            VALUES (@id, @email, @normalized, @hash)
            ON CONFLICT (email_normalized) DO NOTHING
            RETURNING id
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("email", user.Email);
            insert.Parameters.AddWithValue("normalized", user.Email.Trim().ToUpperInvariant());
            insert.Parameters.AddWithValue("hash", user.PasswordHash);
            var created = await insert.ExecuteScalarAsync(cancellationToken);
            if (created is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return RegistrationResult.EmailAlreadyExists;
            }
        }

        await using (var role = new NpgsqlCommand("""
            INSERT INTO user_roles(user_id, role_name) VALUES (@id, 'user')
            """, connection, transaction))
        {
            role.Parameters.AddWithValue("id", id);
            await role.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return RegistrationResult.Created;
    }

    public async Task<UserCredential?> FindCredentialAsync(string normalizedEmail, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            SELECT u.id, u.email, u.password_hash, u.is_active,
                   COALESCE(array_agg(ur.role_name) FILTER (WHERE ur.role_name IS NOT NULL), ARRAY[]::text[]) AS roles
            FROM users u
            LEFT JOIN user_roles ur ON ur.user_id = u.id
            WHERE u.email_normalized = @email
            GROUP BY u.id
            """, connection);
        command.Parameters.AddWithValue("email", normalizedEmail.Trim().ToUpperInvariant());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new UserCredential(
            reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetFieldValue<string[]>(4), reader.GetBoolean(3));
    }

    public async Task<IReadOnlyList<PublicReport>> GetPublicReportsAsync(CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT r.id, r.road_issue_id, ST_Y(r.location::geometry), ST_X(r.location::geometry), r.published_at,
                   ma.id,
                   (SELECT count(DISTINCT o.user_id)::int FROM observations o WHERE o.road_issue_id=ri.id),
                   (SELECT count(DISTINCT r2.road_issue_id)::int FROM reports r2 JOIN road_issues i2 ON i2.id=r2.road_issue_id
                    JOIN media_assets m2 ON m2.id=r2.safe_media_asset_id AND m2.kind='public-crop' AND m2.visibility='public-approved'
                    WHERE r2.is_current AND r2.visibility='public' AND i2.status IN ('New','Investigating')
                    AND ST_Equals(r2.location::geometry,r.location::geometry))
            FROM reports r
            JOIN road_issues ri ON ri.id = r.road_issue_id
            JOIN media_assets ma
                   ON ma.id = r.safe_media_asset_id AND ma.kind = 'public-crop' AND ma.visibility = 'public-approved'
            WHERE r.is_current AND r.visibility = 'public' AND ri.status IN ('New','Investigating')
            ORDER BY r.published_at DESC, r.id
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var reports = new List<PublicReport>();
        while (await reader.ReadAsync(cancellationToken)) reports.Add(ReadPublicReport(reader));
        return reports;
    }

    public async Task<PublicReport?> GetPublicReportAsync(Guid reportId, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT r.id, r.road_issue_id, ST_Y(r.location::geometry), ST_X(r.location::geometry), r.published_at,
                   ma.id,
                   (SELECT count(DISTINCT o.user_id)::int FROM observations o WHERE o.road_issue_id=ri.id),
                   (SELECT count(DISTINCT r2.road_issue_id)::int FROM reports r2 JOIN road_issues i2 ON i2.id=r2.road_issue_id
                    JOIN media_assets m2 ON m2.id=r2.safe_media_asset_id AND m2.kind='public-crop' AND m2.visibility='public-approved'
                    WHERE r2.is_current AND r2.visibility='public' AND i2.status IN ('New','Investigating')
                    AND ST_Equals(r2.location::geometry,r.location::geometry))
            FROM reports r
            JOIN road_issues ri ON ri.id = r.road_issue_id
            JOIN media_assets ma
                   ON ma.id = r.safe_media_asset_id AND ma.kind = 'public-crop' AND ma.visibility = 'public-approved'
            WHERE r.id = @id AND r.is_current AND r.visibility = 'public' AND ri.status IN ('New','Investigating')
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", reportId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadPublicReport(reader) : null;
    }

    public async Task<OwnedSubmission?> GetSubmissionAsync(Guid submissionId, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT id, owner_user_id, processing_status, publication_status, match_status,
                   current_media_version, created_at, candidate_list_version, linked_road_issue_id, location_source
            FROM submissions WHERE id = @id
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", submissionId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return ReadOwnedSubmission(reader);
    }

    public async Task<IReadOnlyList<OwnedSubmission>> GetSubmissionsForOwnerAsync(Guid ownerUserId, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT id, owner_user_id, processing_status, publication_status, match_status,
                   current_media_version, created_at, candidate_list_version, linked_road_issue_id, location_source
            FROM submissions
            WHERE owner_user_id = @owner
            ORDER BY created_at DESC, id
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("owner", ownerUserId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var items = new List<OwnedSubmission>();
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(ReadOwnedSubmission(reader));
        }

        return items;
    }

    public async Task<ExistingSubmissionLookup?> FindSubmissionByIdempotencyKeyAsync(Guid ownerUserId, string idempotencyKey, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await FindExistingSubmissionInternalAsync(connection, null, ownerUserId, idempotencyKey, cancellationToken);
    }

    public async Task<SubmissionUploadResult> CreateSubmissionAsync(NewSubmissionUpload upload, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        Guid? insertedId;
        await using (var insertSub = new NpgsqlCommand("""
            INSERT INTO submissions(
                id, owner_user_id, idempotency_key, request_hash, capture_source, location_source,
                processing_status, publication_status, match_status, current_media_version,
                captured_at, measured_at, location, location_accuracy_m)
            VALUES (
                @id, @owner, @key, @requestHash, @captureSource, @locationSource,
                'Queued', 'Pending', 'NotChecked', 1,
                @capturedAt, @measuredAt,
                CASE WHEN @hasLocation THEN ST_SetSRID(ST_MakePoint(@longitude, @latitude), 4326)::geography ELSE NULL END,
                @accuracy)
            ON CONFLICT (owner_user_id, idempotency_key) DO NOTHING
            RETURNING id
            """, connection, transaction))
        {
            insertSub.Parameters.AddWithValue("id", upload.SubmissionId);
            insertSub.Parameters.AddWithValue("owner", upload.OwnerUserId);
            insertSub.Parameters.AddWithValue("key", upload.IdempotencyKey);
            insertSub.Parameters.AddWithValue("requestHash", upload.RequestHash);
            insertSub.Parameters.AddWithValue("captureSource", (object?)upload.CaptureSource ?? DBNull.Value);
            insertSub.Parameters.AddWithValue("locationSource", (object?)upload.LocationSource ?? DBNull.Value);
            insertSub.Parameters.AddWithValue("capturedAt", (object?)upload.CapturedAt ?? DBNull.Value);
            insertSub.Parameters.AddWithValue("measuredAt", (object?)upload.MeasuredAt ?? DBNull.Value);
            var hasLocation = upload.Latitude.HasValue && upload.Longitude.HasValue;
            insertSub.Parameters.AddWithValue("hasLocation", hasLocation);
            insertSub.Parameters.AddWithValue("longitude", NpgsqlDbType.Double, upload.Longitude ?? 0.0);
            insertSub.Parameters.AddWithValue("latitude", NpgsqlDbType.Double, upload.Latitude ?? 0.0);
            insertSub.Parameters.AddWithValue("accuracy", (object?)upload.AccuracyMeters ?? DBNull.Value);

            insertedId = await insertSub.ExecuteScalarAsync(cancellationToken) as Guid?;
        }

        if (insertedId is null)
        {
            var existing = await FindExistingSubmissionInternalAsync(connection, transaction, upload.OwnerUserId, upload.IdempotencyKey, cancellationToken);
            await transaction.RollbackAsync(cancellationToken);
            if (existing is not null && string.Equals(existing.RequestHash, upload.RequestHash, StringComparison.Ordinal))
            {
                return new SubmissionUploadResult(
                    SubmissionUploadResultKind.Existing,
                    existing.SubmissionId,
                    existing.MediaAssetId,
                    existing.JobId,
                    existing.MediaVersion,
                    existing.ProcessingStatus,
                    existing.PublicationStatus,
                    existing.MatchStatus);
            }

            return new SubmissionUploadResult(SubmissionUploadResultKind.Conflict);
        }

        await using (var insertMedia = new NpgsqlCommand("""
            INSERT INTO media_assets(id, submission_id, version, kind, visibility, storage_key, sha256, byte_length, content_type, width, height)
            VALUES (@id, @submissionId, 1, 'original', 'private', @storageKey, @sha256, @byteLength, @contentType, @width, @height)
            """, connection, transaction))
        {
            insertMedia.Parameters.AddWithValue("id", upload.MediaAssetId);
            insertMedia.Parameters.AddWithValue("submissionId", upload.SubmissionId);
            insertMedia.Parameters.AddWithValue("storageKey", upload.StorageKey);
            insertMedia.Parameters.AddWithValue("sha256", upload.Media.Sha256);
            insertMedia.Parameters.AddWithValue("byteLength", upload.Media.ByteLength);
            insertMedia.Parameters.AddWithValue("contentType", upload.Media.ContentType);
            insertMedia.Parameters.AddWithValue("width", upload.Media.Width);
            insertMedia.Parameters.AddWithValue("height", upload.Media.Height);
            await insertMedia.ExecuteNonQueryAsync(cancellationToken);
        }

        var jobId = Guid.NewGuid();
        var jobKey = $"analyze:{upload.SubmissionId:N}:v1";
        await using (var insertJob = new NpgsqlCommand("""
            INSERT INTO jobs(id, submission_id, media_version, job_kind, idempotency_key, status, attempt, max_attempts)
            VALUES (@id, @submissionId, 1, 'analyze', @jobKey, 'Queued', 0, @maxAttempts)
            """, connection, transaction))
        {
            insertJob.Parameters.AddWithValue("id", jobId);
            insertJob.Parameters.AddWithValue("submissionId", upload.SubmissionId);
            insertJob.Parameters.AddWithValue("jobKey", jobKey);
            insertJob.Parameters.AddWithValue("maxAttempts", (object?)upload.ConfiguredMaxAttempts ?? DBNull.Value);
            await insertJob.ExecuteNonQueryAsync(cancellationToken);
        }

        var outboxPayload = JsonSerializer.Serialize(new
        {
            submissionId = upload.SubmissionId,
            mediaAssetId = upload.MediaAssetId,
            mediaVersion = 1,
            jobId
        });
        await using (var insertOutbox = new NpgsqlCommand("""
            INSERT INTO outbox_events(id, event_key, event_type, aggregate_type, aggregate_id, payload)
            VALUES (@id, @eventKey, 'submission-accepted', 'Submission', @aggregateId, @payload::jsonb)
            ON CONFLICT (event_key) DO NOTHING
            """, connection, transaction))
        {
            insertOutbox.Parameters.AddWithValue("id", Guid.NewGuid());
            insertOutbox.Parameters.AddWithValue("eventKey", $"submission-accepted:{upload.SubmissionId:N}:v1");
            insertOutbox.Parameters.AddWithValue("aggregateId", upload.SubmissionId);
            insertOutbox.Parameters.AddWithValue("payload", outboxPayload);
            await insertOutbox.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new SubmissionUploadResult(
            SubmissionUploadResultKind.Created,
            upload.SubmissionId,
            upload.MediaAssetId,
            jobId,
            1,
            nameof(ProcessingStatus.Queued),
            nameof(PublicationStatus.Pending),
            nameof(MatchStatus.NotChecked));
    }

    public async Task<PrivateMediaAssetRecord?> GetPrivateMediaAssetAsync(Guid submissionId, int version, string kind, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT ma.id, ma.submission_id, s.owner_user_id, ma.version, ma.kind, ma.visibility,
                   ma.storage_key, COALESCE(ma.content_type, 'application/octet-stream'), ma.sha256, COALESCE(ma.byte_length, 0)
            FROM media_assets ma
            JOIN submissions s ON s.id = ma.submission_id
            WHERE ma.submission_id = @submissionId AND ma.version = @version AND ma.kind = @kind
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("submissionId", submissionId);
        command.Parameters.AddWithValue("version", version);
        command.Parameters.AddWithValue("kind", kind);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return ReadMediaAsset(reader);
    }

    public async Task<PrivateMediaAssetRecord?> GetApprovedPublicCropAssetAsync(Guid mediaAssetId, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT ma.id, ma.submission_id, s.owner_user_id, ma.version, ma.kind, ma.visibility,
                   ma.storage_key, COALESCE(ma.content_type, 'application/octet-stream'), ma.sha256, COALESCE(ma.byte_length, 0)
            FROM media_assets ma
            JOIN submissions s ON s.id = ma.submission_id
            JOIN road_issues ri ON ri.id = s.linked_road_issue_id
            JOIN reports r ON r.road_issue_id = ri.id AND r.is_current AND r.visibility = 'public'
            WHERE ma.id = @id AND ma.kind = 'public-crop' AND ma.visibility = 'public-approved'
              AND s.publication_status = 'Published' AND s.current_media_version = ma.version
              AND ri.status IN ('New','Investigating')
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", mediaAssetId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return ReadMediaAsset(reader);
    }

    public async Task<IReadOnlySet<string>> ListCommittedStorageKeysAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT storage_key FROM media_assets", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken)) keys.Add(reader.GetString(0));
        return keys;
    }

    public async Task<JobClaimResult> ClaimNextJobAsync(string workerId, TimeSpan leaseDuration, int defaultMaxAttempts, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var lockCmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@key)", connection, transaction))
        {
            lockCmd.Parameters.AddWithValue("key", QueueClaimLockKey);
            await lockCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        ReclaimedLeaseInfo? reclaimed = null;

        // 1) Enforce at most 1 active Processing job; reclaim only if lease expired.
        Guid? activeJobId = null;
        Guid activeSubmissionId = Guid.Empty;
        Guid activeOwnerUserId = Guid.Empty;
        int activeMediaVersion = 0;
        string activeJobKind = "analyze";
        int activeAttempt = 0;
        int activeMaxAttempts = defaultMaxAttempts;
        bool activeExpired = false;

        await using (var activeCheck = new NpgsqlCommand("""
            SELECT j.id, j.submission_id, s.owner_user_id, j.media_version, j.job_kind, j.attempt,
                   COALESCE(j.max_attempts, @defaultMaxAttempts),
                   (j.lease_expires_at IS NULL OR j.lease_expires_at <= now()) AS is_expired
            FROM jobs j
            JOIN submissions s ON s.id = j.submission_id
            WHERE j.status = 'Processing'
            LIMIT 1
            """, connection, transaction))
        {
            activeCheck.Parameters.AddWithValue("defaultMaxAttempts", defaultMaxAttempts);
            await using var reader = await activeCheck.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                activeJobId = reader.GetGuid(0);
                activeSubmissionId = reader.GetGuid(1);
                activeOwnerUserId = reader.GetGuid(2);
                activeMediaVersion = reader.GetInt32(3);
                activeJobKind = reader.GetString(4);
                activeAttempt = reader.GetInt32(5);
                activeMaxAttempts = reader.GetInt32(6);
                activeExpired = reader.GetBoolean(7);
            }
        }

        if (activeJobId.HasValue)
        {
            if (!activeExpired)
            {
                await transaction.CommitAsync(cancellationToken);
                return new JobClaimResult(null);
            }

            if (activeJobKind == "analyze")
            {
                await using var markRunFailed = new NpgsqlCommand("""
                    UPDATE analysis_runs
                    SET processing_status = 'Failed', finished_at = now(), technical_error_code = 'lease_expired'
                    WHERE submission_id = @subId AND media_version = @mv AND attempt = @attempt AND processing_status = 'Processing'
                    """, connection, transaction);
                markRunFailed.Parameters.AddWithValue("subId", activeSubmissionId);
                markRunFailed.Parameters.AddWithValue("mv", activeMediaVersion);
                markRunFailed.Parameters.AddWithValue("attempt", activeAttempt);
                await markRunFailed.ExecuteNonQueryAsync(cancellationToken);
            }

            if (activeAttempt < activeMaxAttempts)
            {
                EnsureTransition(StatusTransitions.CanTransition(ProcessingStatus.Processing, ProcessingStatus.Failed)
                                 && StatusTransitions.CanTransition(ProcessingStatus.Failed, ProcessingStatus.Queued),
                    "Invalid processing retry transition during lease reclaim.");

                await using (var requeue = new NpgsqlCommand("""
                    UPDATE jobs
                    SET status = 'Queued', lease_owner = NULL, lease_expires_at = NULL,
                        available_at = now(), last_error_code = 'lease_expired',
                        last_error_message = 'Worker lease expired before completion', updated_at = now()
                    WHERE id = @jobId
                    """, connection, transaction))
                {
                    requeue.Parameters.AddWithValue("jobId", activeJobId.Value);
                    await requeue.ExecuteNonQueryAsync(cancellationToken);
                }

                if (activeJobKind == "analyze")
                {
                    await using var resetSub = new NpgsqlCommand("""
                        UPDATE submissions
                        SET processing_status = 'Queued', updated_at = now()
                        WHERE id = @subId AND current_media_version = @mv AND processing_status = 'Processing'
                          AND NOT rephoto_requested AND publication_status <> 'Rejected'
                        """, connection, transaction);
                    resetSub.Parameters.AddWithValue("mv", activeMediaVersion);
                    resetSub.Parameters.AddWithValue("subId", activeSubmissionId);
                    await resetSub.ExecuteNonQueryAsync(cancellationToken);
                }

                reclaimed = new ReclaimedLeaseInfo(activeJobId.Value, activeSubmissionId, activeAttempt, "requeued");
            }
            else
            {
                EnsureTransition(StatusTransitions.CanTransition(ProcessingStatus.Processing, ProcessingStatus.Failed),
                    "Invalid processing fail transition during lease reclaim.");

                await using (var failJob = new NpgsqlCommand("""
                    UPDATE jobs
                    SET status = 'Failed', lease_owner = NULL, lease_expires_at = NULL,
                        finished_at = now(), last_error_code = 'lease_expired',
                        last_error_message = 'Worker lease expired at configured attempt bound', updated_at = now()
                    WHERE id = @jobId
                    """, connection, transaction))
                {
                    failJob.Parameters.AddWithValue("jobId", activeJobId.Value);
                    await failJob.ExecuteNonQueryAsync(cancellationToken);
                }

                if (activeJobKind == "analyze")
                {
                    await using var failSub = new NpgsqlCommand("""
                        UPDATE submissions
                        SET processing_status = 'Failed', publication_status = 'Review', match_status = 'ManualReview', updated_at = now()
                        WHERE id = @subId AND current_media_version = @mv AND processing_status = 'Processing'
                          AND NOT rephoto_requested AND publication_status <> 'Rejected'
                        """, connection, transaction);
                    failSub.Parameters.AddWithValue("mv", activeMediaVersion);
                    failSub.Parameters.AddWithValue("subId", activeSubmissionId);
                    var routedToReview = await failSub.ExecuteNonQueryAsync(cancellationToken) == 1;
                    if (!routedToReview)
                    {
                        await using var finish = ReviewCommand("""
                            UPDATE submissions SET processing_status='Failed',updated_at=now()
                            WHERE id=@id AND current_media_version=@version AND processing_status='Processing'
                              AND (rephoto_requested OR publication_status='Rejected')
                            """, connection, transaction, ("id", activeSubmissionId), ("version", activeMediaVersion));
                        await finish.ExecuteNonQueryAsync(cancellationToken);
                    }

                    if (routedToReview) await EmitIdempotentNotificationAsync(
                        connection,
                        transaction,
                        activeOwnerUserId,
                        $"submission-analysis-result:{activeSubmissionId:N}:v{activeMediaVersion}",
                        "analysis-result",
                        "analysis-result",
                        activeSubmissionId,
                        new { submissionId = activeSubmissionId, mediaVersion = activeMediaVersion, outcome = "lease_expired_review" },
                        cancellationToken);
                }

                reclaimed = new ReclaimedLeaseInfo(activeJobId.Value, activeSubmissionId, activeAttempt, "failed-review");
            }
        }

        // 2) Claim the oldest ready Queued job.
        ClaimedAnalysisJob? candidate = null;
        await using (var selectCmd = new NpgsqlCommand("""
            SELECT j.id, j.submission_id, s.owner_user_id, ma.id, j.media_version, j.attempt,
                   COALESCE(j.max_attempts, @defaultMaxAttempts),
                   ma.storage_key, COALESCE(ma.content_type, 'application/octet-stream'),
                   ma.sha256, COALESCE(ma.byte_length, 0), COALESCE(ma.width, 0), COALESCE(ma.height, 0),
                   j.job_kind,
                   CASE WHEN s.location IS NOT NULL THEN ST_Y(s.location::geometry) ELSE NULL END,
                   CASE WHEN s.location IS NOT NULL THEN ST_X(s.location::geometry) ELSE NULL END,
                   s.location_accuracy_m, s.measured_at, s.location_source,
                   crop.storage_key, crop.sha256
            FROM jobs j
            JOIN submissions s ON s.id = j.submission_id
            JOIN media_assets ma ON ma.submission_id = j.submission_id AND ma.version = j.media_version AND ma.kind = 'original'
            LEFT JOIN media_assets crop ON crop.submission_id = j.submission_id AND crop.version = j.media_version AND crop.kind = 'public-crop'
            WHERE j.status = 'Queued' AND j.available_at <= now()
            ORDER BY j.available_at ASC, j.created_at ASC, j.id ASC
            LIMIT 1
            FOR UPDATE OF j SKIP LOCKED
            """, connection, transaction))
        {
            selectCmd.Parameters.AddWithValue("defaultMaxAttempts", defaultMaxAttempts);
            await using var reader = await selectCmd.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                var nextAttempt = reader.GetInt32(5) + 1;
                candidate = new ClaimedAnalysisJob(
                    reader.GetGuid(0),
                    reader.GetGuid(1),
                    reader.GetGuid(2),
                    reader.GetGuid(3),
                    reader.GetInt32(4),
                    nextAttempt,
                    reader.GetInt32(6),
                    workerId,
                    DateTimeOffset.UtcNow.Add(leaseDuration),
                    reader.GetString(7),
                    reader.GetString(8),
                    reader.GetString(9),
                    reader.GetInt64(10),
                    reader.GetInt32(11),
                    reader.GetInt32(12),
                    reader.GetString(13),
                    reader.IsDBNull(14) ? null : reader.GetDouble(14),
                    reader.IsDBNull(15) ? null : reader.GetDouble(15),
                    reader.IsDBNull(16) ? null : reader.GetDouble(16),
                    reader.IsDBNull(17) ? null : reader.GetFieldValue<DateTimeOffset>(17),
                    reader.IsDBNull(18) ? null : reader.GetString(18),
                    reader.IsDBNull(19) ? null : reader.GetString(19),
                    reader.IsDBNull(20) ? null : reader.GetString(20));
            }
        }

        if (candidate is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return new JobClaimResult(null, reclaimed);
        }

        EnsureTransition(StatusTransitions.CanTransition(ProcessingStatus.Queued, ProcessingStatus.Processing),
            "Invalid Queued -> Processing transition.");

        DateTimeOffset actualLeaseExpiry;
        await using (var claimCmd = new NpgsqlCommand("""
            UPDATE jobs
            SET status = 'Processing',
                attempt = @attempt,
                lease_owner = @workerId,
                lease_expires_at = now() + @leaseDuration,
                started_at = COALESCE(started_at, now()),
                updated_at = now()
            WHERE id = @jobId
            RETURNING lease_expires_at
            """, connection, transaction))
        {
            claimCmd.Parameters.AddWithValue("attempt", candidate.Attempt);
            claimCmd.Parameters.AddWithValue("workerId", workerId);
            claimCmd.Parameters.AddWithValue("leaseDuration", leaseDuration);
            claimCmd.Parameters.AddWithValue("jobId", candidate.JobId);
            var rawExpiry = await claimCmd.ExecuteScalarAsync(cancellationToken);
            actualLeaseExpiry = rawExpiry switch
            {
                DateTimeOffset dto => dto,
                DateTime dt => new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc)),
                _ => candidate.LeaseExpiresAt
            };
        }

        if (candidate.JobKind == "analyze")
        {
            await using (var updateSub = new NpgsqlCommand("""
                UPDATE submissions
                SET processing_status = 'Processing', updated_at = now()
                WHERE id = @subId AND current_media_version = @mv AND NOT rephoto_requested AND publication_status <> 'Rejected'
                """, connection, transaction))
            {
                updateSub.Parameters.AddWithValue("subId", candidate.SubmissionId);
                updateSub.Parameters.AddWithValue("mv", candidate.MediaVersion);
                await updateSub.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var upsertRun = new NpgsqlCommand("""
                INSERT INTO analysis_runs(id, submission_id, media_version, attempt, processing_status, started_at)
                VALUES (@id, @subId, @mv, @attempt, 'Processing', now())
                ON CONFLICT (submission_id, media_version, attempt)
                DO UPDATE SET processing_status = 'Processing', started_at = now(), finished_at = NULL, technical_error_code = NULL
                """, connection, transaction);
            upsertRun.Parameters.AddWithValue("id", Guid.NewGuid());
            upsertRun.Parameters.AddWithValue("subId", candidate.SubmissionId);
            upsertRun.Parameters.AddWithValue("mv", candidate.MediaVersion);
            upsertRun.Parameters.AddWithValue("attempt", candidate.Attempt);
            await upsertRun.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new JobClaimResult(candidate with { LeaseExpiresAt = actualLeaseExpiry }, reclaimed);
    }

    public async Task<bool> RenewJobLeaseAsync(Guid jobId, string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            UPDATE jobs
            SET lease_expires_at = now() + @leaseDuration, updated_at = now()
            WHERE id = @jobId AND status = 'Processing' AND lease_owner = @workerId
            """, connection);
        command.Parameters.AddWithValue("leaseDuration", leaseDuration);
        command.Parameters.AddWithValue("jobId", jobId);
        command.Parameters.AddWithValue("workerId", workerId);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task<bool> CompleteJobFailureAsync(
        ClaimedAnalysisJob job,
        string errorCode,
        string errorMessage,
        TimeSpan retryDelay,
        CancellationToken cancellationToken)
    {
        var willRetry = job.Attempt < job.ConfiguredMaxAttempts;
        EnsureTransition(StatusTransitions.CanTransition(ProcessingStatus.Processing, ProcessingStatus.Failed),
            "Invalid Processing -> Failed transition.");
        if (willRetry)
        {
            EnsureTransition(StatusTransitions.CanTransition(ProcessingStatus.Failed, ProcessingStatus.Queued),
                "Invalid Failed -> Queued retry transition.");
        }

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var truncatedMessage = errorMessage.Length <= 500 ? errorMessage : errorMessage[..500];

        if (willRetry)
        {
            await using (var requeue = new NpgsqlCommand("""
                UPDATE jobs
                SET status = 'Queued', lease_owner = NULL, lease_expires_at = NULL,
                    available_at = now() + @retryDelay,
                    last_error_code = @errorCode, last_error_message = @errorMessage, updated_at = now()
                WHERE id = @jobId AND status = 'Processing' AND lease_owner = @workerId
                """, connection, transaction))
            {
                requeue.Parameters.AddWithValue("retryDelay", retryDelay);
                requeue.Parameters.AddWithValue("errorCode", errorCode);
                requeue.Parameters.AddWithValue("errorMessage", truncatedMessage);
                requeue.Parameters.AddWithValue("jobId", job.JobId);
                requeue.Parameters.AddWithValue("workerId", job.LeaseOwner);
                if (await requeue.ExecuteNonQueryAsync(cancellationToken) != 1)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return false;
                }
            }

            if (job.JobKind == "analyze")
            {
                await using (var updateRun = new NpgsqlCommand("""
                    UPDATE analysis_runs
                    SET processing_status = 'Failed', finished_at = now(), technical_error_code = @errorCode
                    WHERE submission_id = @subId AND media_version = @mv AND attempt = @attempt
                    """, connection, transaction))
                {
                    updateRun.Parameters.AddWithValue("errorCode", errorCode);
                    updateRun.Parameters.AddWithValue("subId", job.SubmissionId);
                    updateRun.Parameters.AddWithValue("mv", job.MediaVersion);
                    updateRun.Parameters.AddWithValue("attempt", job.Attempt);
                    await updateRun.ExecuteNonQueryAsync(cancellationToken);
                }

                await using (var updateSub = new NpgsqlCommand("""
                    UPDATE submissions
                    SET processing_status = 'Queued', updated_at = now()
                    WHERE id = @subId AND current_media_version = @mv AND NOT rephoto_requested AND publication_status <> 'Rejected'
                    """, connection, transaction))
                {
                    updateSub.Parameters.AddWithValue("subId", job.SubmissionId);
                    updateSub.Parameters.AddWithValue("mv", job.MediaVersion);
                    await updateSub.ExecuteNonQueryAsync(cancellationToken);
                }
            }
        }
        else
        {
            await using (var failJob = new NpgsqlCommand("""
                UPDATE jobs
                SET status = 'Failed', lease_owner = NULL, lease_expires_at = NULL,
                    finished_at = now(),
                    last_error_code = @errorCode, last_error_message = @errorMessage, updated_at = now()
                WHERE id = @jobId AND status = 'Processing' AND lease_owner = @workerId
                """, connection, transaction))
            {
                failJob.Parameters.AddWithValue("errorCode", errorCode);
                failJob.Parameters.AddWithValue("errorMessage", truncatedMessage);
                failJob.Parameters.AddWithValue("jobId", job.JobId);
                failJob.Parameters.AddWithValue("workerId", job.LeaseOwner);
                if (await failJob.ExecuteNonQueryAsync(cancellationToken) != 1)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return false;
                }
            }

            if (job.JobKind == "analyze")
            {
                await using (var updateRun = new NpgsqlCommand("""
                    UPDATE analysis_runs
                    SET processing_status = 'Failed', finished_at = now(), technical_error_code = @errorCode
                    WHERE submission_id = @subId AND media_version = @mv AND attempt = @attempt
                    """, connection, transaction))
                {
                    updateRun.Parameters.AddWithValue("errorCode", errorCode);
                    updateRun.Parameters.AddWithValue("subId", job.SubmissionId);
                    updateRun.Parameters.AddWithValue("mv", job.MediaVersion);
                    updateRun.Parameters.AddWithValue("attempt", job.Attempt);
                    await updateRun.ExecuteNonQueryAsync(cancellationToken);
                }

                // AC-09: photo preserved; exhausted technical failures route to admin Review, never auto-Rejected.
                bool routedToReview;
                await using (var updateSub = new NpgsqlCommand("""
                    UPDATE submissions
                    SET processing_status = 'Failed', publication_status = 'Review', match_status = 'ManualReview', updated_at = now()
                    WHERE id = @subId AND current_media_version = @mv AND NOT rephoto_requested AND publication_status <> 'Rejected'
                    """, connection, transaction))
                {
                    updateSub.Parameters.AddWithValue("subId", job.SubmissionId);
                    updateSub.Parameters.AddWithValue("mv", job.MediaVersion);
                    routedToReview = await updateSub.ExecuteNonQueryAsync(cancellationToken) == 1;
                }

                if (!routedToReview)
                {
                    await using var finish=ReviewCommand("""
                      UPDATE submissions SET processing_status='Failed',updated_at=now()
                      WHERE id=@id AND current_media_version=@version AND (rephoto_requested OR publication_status='Rejected')
                      """,connection,transaction,("id",job.SubmissionId),("version",job.MediaVersion));
                    await finish.ExecuteNonQueryAsync(cancellationToken);
                }
                if (routedToReview) await EmitIdempotentNotificationAsync(
                    connection,
                    transaction,
                    job.OwnerUserId,
                    $"submission-analysis-result:{job.SubmissionId:N}:v{job.MediaVersion}",
                    "analysis-result",
                    "analysis-result",
                    job.SubmissionId,
                    new { submissionId = job.SubmissionId, mediaVersion = job.MediaVersion, attempt = job.Attempt, errorCode, routedToReview = true },
                    cancellationToken);
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<ObservationWriteResult> CreateObservationAsync(NewObservation observation, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await AcquireFinalWriteLockAsync(connection, transaction, cancellationToken);

        // 1) Check idempotency key first so conflicting reuse always returns 409 Conflict (AC-04 / G03 contract).
        await using (var idemLookup = new NpgsqlCommand("""
            SELECT id, road_issue_id
            FROM observations
            WHERE user_id = @user AND idempotency_key = @key
            LIMIT 1
            """, connection, transaction))
        {
            idemLookup.Parameters.AddWithValue("user", observation.UserId);
            idemLookup.Parameters.AddWithValue("key", observation.IdempotencyKey);
            await using var reader = await idemLookup.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                var existingId = reader.GetGuid(0);
                var existingIssueId = reader.GetGuid(1);
                await reader.CloseAsync();
                if (existingIssueId == observation.RoadIssueId)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return new ObservationWriteResult(ObservationWriteResultKind.Existing, existingId, PolicyVersion: locationPolicy.Version);
                }

                await transaction.RollbackAsync(cancellationToken);
                return new ObservationWriteResult(ObservationWriteResultKind.Conflict);
            }
        }

        // 2) Verify target road issue is active & published, and measure PostGIS geodesic distance (G06 / K05 / AC-10).
        var measurement = new LocationMeasurement(
            observation.Latitude,
            observation.Longitude,
            observation.AccuracyMeters,
            observation.MeasuredAt,
            observation.LocationSource);

        var distance = await _nearbyQuery.FindDistanceAsync(
            new RoadIssueId(observation.RoadIssueId),
            measurement,
            connection,
            transaction,
            cancellationToken);
        if (distance is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new ObservationWriteResult(ObservationWriteResultKind.RoadIssueNotFound);
        }

        var proximity = locationPolicy.CheckProximity(measurement, distance.Value, DateTimeOffset.UtcNow);
        if (proximity != ProximityResult.Accepted)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new ObservationWriteResult(
                ObservationWriteResultKind.ProximityRejected,
                ProximityFailure: proximity,
                DistanceMeters: distance.Value,
                PolicyVersion: locationPolicy.Version);
        }

        // 3) Enforce unique (road_issue_id, user_id) so one user is never counted twice (AC-10).
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO observations(id, road_issue_id, user_id, idempotency_key, location, measured_at, accuracy_m, observation_kind, independently_confirmed)
            VALUES (@id, @issue, @user, @key,
                    ST_SetSRID(ST_MakePoint(@longitude, @latitude), 4326)::geography,
                    @measured, @accuracy, 'photoless', true)
            ON CONFLICT DO NOTHING
            RETURNING id
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("id", Guid.NewGuid());
            insert.Parameters.AddWithValue("issue", observation.RoadIssueId);
            insert.Parameters.AddWithValue("user", observation.UserId);
            insert.Parameters.AddWithValue("key", observation.IdempotencyKey);
            insert.Parameters.AddWithValue("longitude", NpgsqlDbType.Double, observation.Longitude);
            insert.Parameters.AddWithValue("latitude", NpgsqlDbType.Double, observation.Latitude);
            insert.Parameters.AddWithValue("measured", observation.MeasuredAt);
            insert.Parameters.AddWithValue("accuracy", NpgsqlDbType.Double, observation.AccuracyMeters);
            if (await insert.ExecuteScalarAsync(cancellationToken) is Guid inserted)
            {
                await WriteAuditLogAsync(
                    connection,
                    transaction,
                    $"observation-confirmed:{inserted:N}",
                    observation.UserId,
                    "Observation",
                    inserted,
                    "photoless-confirm",
                    null,
                    null,
                    new { roadIssueId = observation.RoadIssueId, distanceMeters = distance.Value, policyVersion = locationPolicy.Version },
                    cancellationToken);

                await transaction.CommitAsync(cancellationToken);
                return new ObservationWriteResult(
                    ObservationWriteResultKind.Created,
                    inserted,
                    DistanceMeters: distance.Value,
                    PolicyVersion: locationPolicy.Version);
            }
        }

        await using (var existingByUserIssue = new NpgsqlCommand("""
            SELECT id
            FROM observations
            WHERE road_issue_id = @issue AND user_id = @user
            LIMIT 1
            """, connection, transaction))
        {
            existingByUserIssue.Parameters.AddWithValue("issue", observation.RoadIssueId);
            existingByUserIssue.Parameters.AddWithValue("user", observation.UserId);
            if (await existingByUserIssue.ExecuteScalarAsync(cancellationToken) is Guid existingId)
            {
                await using var independent = new NpgsqlCommand("UPDATE observations SET independently_confirmed = true WHERE id = @id", connection, transaction);
                independent.Parameters.AddWithValue("id", existingId);
                await independent.ExecuteNonQueryAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new ObservationWriteResult(
                    ObservationWriteResultKind.Existing,
                    existingId,
                    DistanceMeters: distance.Value,
                    PolicyVersion: locationPolicy.Version);
            }
        }

        await transaction.RollbackAsync(cancellationToken);
        return new ObservationWriteResult(ObservationWriteResultKind.Conflict);
    }

    public async Task<IReadOnlyList<AuthenticatedUser>> GetUsersForAdminAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            SELECT u.id, u.email,
                   COALESCE(array_agg(ur.role_name) FILTER (WHERE ur.role_name IS NOT NULL), ARRAY[]::text[]) AS roles
            FROM users u LEFT JOIN user_roles ur ON ur.user_id = u.id
            GROUP BY u.id ORDER BY u.created_at, u.id
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var users = new List<AuthenticatedUser>();
        while (await reader.ReadAsync(cancellationToken))
            users.Add(new AuthenticatedUser(reader.GetGuid(0), reader.GetString(1), reader.GetFieldValue<string[]>(2)));
        return users;
    }

    private static async Task<ExistingSubmissionLookup?> FindExistingSubmissionInternalAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        Guid ownerUserId,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT s.id, ma.id, j.id, s.request_hash, s.current_media_version,
                   s.processing_status, s.publication_status, s.match_status
            FROM submissions s
            LEFT JOIN media_assets ma ON ma.submission_id = s.id AND ma.version = s.current_media_version AND ma.kind = 'original'
            LEFT JOIN jobs j ON j.submission_id = s.id AND j.media_version = s.current_media_version AND j.job_kind = 'analyze'
            WHERE s.owner_user_id = @owner AND s.idempotency_key = @key
            """, connection, transaction);
        command.Parameters.AddWithValue("owner", ownerUserId);
        command.Parameters.AddWithValue("key", idempotencyKey);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new ExistingSubmissionLookup(
            reader.GetGuid(0),
            reader.IsDBNull(1) ? null : reader.GetGuid(1),
            reader.IsDBNull(2) ? null : reader.GetGuid(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetInt32(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7));
    }

    private static async Task AcquireFinalWriteLockAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var lockCmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@key)", connection, transaction);
        lockCmd.Parameters.AddWithValue("key", FinalWriteLockKey);
        await lockCmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task EmitIdempotentNotificationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid userId,
        string eventKey,
        string eventType,
        string notificationKind,
        Guid submissionId,
        object payloadObj,
        CancellationToken cancellationToken)
    {
        var payloadJson = JsonSerializer.Serialize(payloadObj);
        Guid eventId;
        await using (var insertOutbox = new NpgsqlCommand("""
            INSERT INTO outbox_events(id, event_key, event_type, aggregate_type, aggregate_id, payload)
            VALUES (@id, @eventKey, @eventType, 'Submission', @aggregateId, @payload::jsonb)
            ON CONFLICT (event_key) DO NOTHING
            RETURNING id
            """, connection, transaction))
        {
            insertOutbox.Parameters.AddWithValue("id", Guid.NewGuid());
            insertOutbox.Parameters.AddWithValue("eventKey", eventKey);
            insertOutbox.Parameters.AddWithValue("eventType", eventType);
            insertOutbox.Parameters.AddWithValue("aggregateId", submissionId);
            insertOutbox.Parameters.AddWithValue("payload", payloadJson);
            var inserted = await insertOutbox.ExecuteScalarAsync(cancellationToken);
            if (inserted is Guid id)
            {
                eventId = id;
            }
            else
            {
                await using var selectOutbox = new NpgsqlCommand("SELECT id FROM outbox_events WHERE event_key = @eventKey", connection, transaction);
                selectOutbox.Parameters.AddWithValue("eventKey", eventKey);
                eventId = (Guid)(await selectOutbox.ExecuteScalarAsync(cancellationToken))!;
            }
        }

        await using var insertNotification = new NpgsqlCommand("""
            INSERT INTO notifications(id, user_id, source_event_id, kind)
            VALUES (@id, @userId, @eventId, @kind)
            ON CONFLICT (user_id, source_event_id) DO NOTHING
            """, connection, transaction);
        insertNotification.Parameters.AddWithValue("id", Guid.NewGuid());
        insertNotification.Parameters.AddWithValue("userId", userId);
        insertNotification.Parameters.AddWithValue("eventId", eventId);
        insertNotification.Parameters.AddWithValue("kind", notificationKind);
        await insertNotification.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task WriteAuditLogAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string eventKey,
        Guid? actorUserId,
        string entityType,
        Guid entityId,
        string action,
        string? reason,
        object? beforeState,
        object? afterState,
        CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO audit_logs(id, event_key, actor_user_id, entity_type, entity_id, action, reason, before_state, after_state)
            VALUES (@id, @eventKey, @actor, @entityType, @entityId, @action, @reason, @before::jsonb, @after::jsonb)
            ON CONFLICT (event_key) DO NOTHING
            """, connection, transaction);
        cmd.Parameters.AddWithValue("id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("eventKey", eventKey);
        cmd.Parameters.AddWithValue("actor", (object?)actorUserId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("entityType", entityType);
        cmd.Parameters.AddWithValue("entityId", entityId);
        cmd.Parameters.AddWithValue("action", action);
        cmd.Parameters.AddWithValue("reason", (object?)reason ?? DBNull.Value);
        cmd.Parameters.AddWithValue("before", beforeState is null ? DBNull.Value : JsonSerializer.Serialize(beforeState));
        cmd.Parameters.AddWithValue("after", afterState is null ? DBNull.Value : JsonSerializer.Serialize(afterState));
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void EnsureTransition(bool allowed, string message)
    {
        if (!allowed) throw new InvalidOperationException(message);
    }

    private static PublicReport ReadPublicReport(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetGuid(1),
        reader.GetDouble(2),
        reader.GetDouble(3),
        reader.GetFieldValue<DateTimeOffset>(4),
        reader.IsDBNull(5) ? null : reader.GetGuid(5),
        reader.GetInt32(6), reader.GetInt32(7));

    private static OwnedSubmission ReadOwnedSubmission(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetGuid(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.GetInt32(5),
        reader.GetFieldValue<DateTimeOffset>(6),
        reader.GetInt32(7),
        reader.IsDBNull(8) ? null : reader.GetGuid(8),
        reader.IsDBNull(9) ? null : reader.GetString(9));

    private static PrivateMediaAssetRecord ReadMediaAsset(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetGuid(1),
        reader.GetGuid(2),
        reader.GetInt32(3),
        reader.GetString(4),
        reader.GetString(5),
        reader.GetString(6),
        reader.GetString(7),
        reader.GetString(8),
        reader.GetInt64(9));

    public static LocationSource ParseLocationSourceOrDefault(string? raw, LocationSource fallback) =>
        raw?.Trim().ToLowerInvariant() switch
        {
            "gps" => LocationSource.Gps,
            "exif" => LocationSource.Exif,
            "pin" => LocationSource.Pin,
            _ => fallback
        };
}
