using SawFlaw.Application;
using SawFlaw.Domain;
using SawFlaw.Domain.Matching;
using SawFlaw.Infrastructure.Matching;
using Npgsql;
using NpgsqlTypes;

namespace SawFlaw.Infrastructure;

public sealed partial class PostgresSawFlawStore
{
    public async Task<IReadOnlyList<VisualScoreCandidate>> FindVisualScoreCandidatesAsync(
        LocationMeasurement measurement,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var nearby = await _nearbyQuery.FindAsync(measurement, connection, null, cancellationToken);
        if (nearby.Issues.Count == 0)
            return [];

        var assetIds = nearby.Issues
            .Where(i => i.SafeMediaAssetId.HasValue)
            .Select(i => i.SafeMediaAssetId!.Value)
            .Distinct()
            .ToArray();

        var storageKeys = new Dictionary<Guid, string>();
        if (assetIds.Length > 0)
        {
            await using var cmd = new NpgsqlCommand("""
                SELECT id, storage_key
                FROM media_assets
                WHERE id = ANY(@ids) AND kind = 'public-crop' AND visibility = 'public-approved'
                """, connection);
            cmd.Parameters.AddWithValue("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid, assetIds);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                storageKeys[reader.GetGuid(0)] = reader.GetString(1);
            }
        }

        return nearby.Issues
            .Select(i =>
            {
                var safeId = i.SafeMediaAssetId is { } id && storageKeys.ContainsKey(id) ? id : (Guid?)null;
                var key = safeId is { } approvedId ? storageKeys[approvedId] : null;
                return new VisualScoreCandidate(i.RoadIssueId.Value, safeId, key);
            })
            .ToList();
    }

    public async Task<bool> CompleteJobSuccessAsync(
        ClaimedAnalysisJob job,
        InferenceResponse response,
        IReadOnlyList<OrientedDetection>? orientedDetections,
        PreparedCropAsset? preparedCrop,
        VisualScoreResponse? visualScores,
        CancellationToken cancellationToken)
    {
        EnsureTransition(StatusTransitions.CanTransition(ProcessingStatus.Processing, ProcessingStatus.Succeeded),
            "Invalid Processing -> Succeeded transition.");

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var needsCandidateCheck = response.Outcome == InferenceOutcomeKind.Detected
            && preparedCrop is not null
            && job.Latitude.HasValue && job.Longitude.HasValue;
        var hasLocationForAwaiting = response.Outcome == InferenceOutcomeKind.AwaitingUser
            && job.Latitude.HasValue && job.Longitude.HasValue;

        if (needsCandidateCheck || hasLocationForAwaiting)
        {
            await AcquireFinalWriteLockAsync(connection, transaction, cancellationToken);
        }

        // Fencing check: only complete if this worker still owns the Processing lease.
        await using (var completeJob = new NpgsqlCommand("""
            UPDATE jobs
            SET status = 'Succeeded', lease_owner = NULL, lease_expires_at = NULL,
                finished_at = now(), last_error_code = NULL, last_error_message = NULL, updated_at = now()
            WHERE id = @jobId AND status = 'Processing' AND lease_owner = @workerId
            """, connection, transaction))
        {
            completeJob.Parameters.AddWithValue("jobId", job.JobId);
            completeJob.Parameters.AddWithValue("workerId", job.LeaseOwner);
            if (await completeJob.ExecuteNonQueryAsync(cancellationToken) != 1)
            {
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }
        }

        Guid analysisRunId;
        await using (var updateRun = new NpgsqlCommand("""
            UPDATE analysis_runs
            SET processing_status = 'Succeeded',
                model_version = @modelVersion,
                policy_version = @policyVersion,
                finished_at = now(),
                technical_error_code = @errorCode
            WHERE submission_id = @subId AND media_version = @mv AND attempt = @attempt
            RETURNING id
            """, connection, transaction))
        {
            updateRun.Parameters.AddWithValue("modelVersion", response.ModelVersion);
            updateRun.Parameters.AddWithValue("policyVersion", response.PolicyVersion);
            updateRun.Parameters.AddWithValue("errorCode", (object?)response.ErrorCode ?? DBNull.Value);
            updateRun.Parameters.AddWithValue("subId", job.SubmissionId);
            updateRun.Parameters.AddWithValue("mv", job.MediaVersion);
            updateRun.Parameters.AddWithValue("attempt", job.Attempt);
            analysisRunId = (Guid)(await updateRun.ExecuteScalarAsync(cancellationToken))!;
        }

        // Persist detections using backend-selected primary flag (K01 / ADR-007).
        var detectionsToPersist = orientedDetections is { Count: > 0 }
            ? orientedDetections
            : SelectFallbackDetections(response.Detections, job.Width, job.Height);

        var hasPrimaryDetection = detectionsToPersist.Any(d => d.IsPrimary);
        foreach (var d in detectionsToPersist)
        {
            await using var insertDet = new NpgsqlCommand("""
                INSERT INTO detections(id, analysis_run_id, detection_index, confidence, x, y, width, height, is_primary)
                VALUES (@id, @runId, @idx, @conf, @x, @y, @w, @h, @isPrimary)
                ON CONFLICT (analysis_run_id, detection_index) DO NOTHING
                """, connection, transaction);
            insertDet.Parameters.AddWithValue("id", Guid.NewGuid());
            insertDet.Parameters.AddWithValue("runId", analysisRunId);
            insertDet.Parameters.AddWithValue("idx", d.DetectionIndex);
            insertDet.Parameters.AddWithValue("conf", d.Confidence);
            insertDet.Parameters.AddWithValue("x", d.X);
            insertDet.Parameters.AddWithValue("y", d.Y);
            insertDet.Parameters.AddWithValue("w", d.Width);
            insertDet.Parameters.AddWithValue("h", d.Height);
            insertDet.Parameters.AddWithValue("isPrimary", d.IsPrimary);
            await insertDet.ExecuteNonQueryAsync(cancellationToken);
        }

        // Persist EXIF-stripped primary crop as private until admin approves (ADR-009 / AC-07).
        if (preparedCrop is not null)
        {
            await using var insertCrop = new NpgsqlCommand("""
                INSERT INTO media_assets(id, submission_id, version, kind, visibility, storage_key, sha256, byte_length, content_type, width, height)
                VALUES (@id, @subId, @mv, 'public-crop', 'private', @storageKey, @sha256, @byteLength, @contentType, @width, @height)
                ON CONFLICT (submission_id, version, kind) DO NOTHING
                """, connection, transaction);
            insertCrop.Parameters.AddWithValue("id", preparedCrop.MediaAssetId);
            insertCrop.Parameters.AddWithValue("subId", job.SubmissionId);
            insertCrop.Parameters.AddWithValue("mv", job.MediaVersion);
            insertCrop.Parameters.AddWithValue("storageKey", preparedCrop.StorageKey);
            insertCrop.Parameters.AddWithValue("sha256", preparedCrop.Sha256);
            insertCrop.Parameters.AddWithValue("byteLength", preparedCrop.ByteLength);
            insertCrop.Parameters.AddWithValue("contentType", preparedCrop.ContentType);
            insertCrop.Parameters.AddWithValue("width", preparedCrop.Width);
            insertCrop.Parameters.AddWithValue("height", preparedCrop.Height);
            await insertCrop.ExecuteNonQueryAsync(cancellationToken);
        }

        // Read current submission version state (ignore stale media versions).
        int currentMediaVersion = 0;
        int currentListVersion = 0;
        bool rephotoRequested = false;
        bool rejected = false;
        await using (var subRow = new NpgsqlCommand("""
            SELECT current_media_version, candidate_list_version, rephoto_requested, publication_status
            FROM submissions
            WHERE id = @subId
            FOR UPDATE
            """, connection, transaction))
        {
            subRow.Parameters.AddWithValue("subId", job.SubmissionId);
            await using var reader = await subRow.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                currentMediaVersion = reader.GetInt32(0);
                currentListVersion = reader.GetInt32(1);
                rephotoRequested = reader.GetBoolean(2);
                rejected = reader.GetString(3) == "Rejected";
            }
        }

        if (currentMediaVersion != job.MediaVersion || rephotoRequested || rejected)
        {
            if (currentMediaVersion == job.MediaVersion)
            {
                await using var finish=ReviewCommand("""
                  UPDATE submissions SET processing_status='Succeeded',updated_at=now() WHERE id=@id AND current_media_version=@version
                  """,connection,transaction,("id",job.SubmissionId),("version",job.MediaVersion));
                await finish.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return true;
        }

        string targetPub;
        string targetMatch;
        int newListVersion = currentListVersion;
        string eventKey;
        string eventType;
        string notificationKind;
        object notificationPayload;

        switch (response.Outcome)
        {
            case InferenceOutcomeKind.AwaitingUser:
                EnsureTransition(
                    StatusTransitions.CanTransition(MatchStatus.NotChecked, MatchStatus.CandidateFound)
                    && StatusTransitions.CanTransition(MatchStatus.CandidateFound, MatchStatus.AwaitingUser),
                    "Invalid match transition to AwaitingUser.");

                if (hasLocationForAwaiting)
                {
                    var measurement = BuildSubmissionMeasurement(job.Latitude!.Value, job.Longitude!.Value, job.AccuracyMeters, job.MeasuredAt, job.LocationSource);
                    var nearby = await _nearbyQuery.FindAsync(measurement, connection, transaction, cancellationToken);
                    if (nearby.Issues.Count > 0)
                    {
                        newListVersion = await InsertCandidateListAsync(
                            connection, transaction, job.SubmissionId, job.MediaVersion,
                            await NextListVersionAsync(connection, transaction, job.SubmissionId, cancellationToken),
                            nearby, visualScores, cancellationToken);
                    }
                }

                targetPub = nameof(PublicationStatus.Pending);
                targetMatch = nameof(MatchStatus.AwaitingUser);
                eventKey = $"submission-match-request:{job.SubmissionId:N}:v{job.MediaVersion}";
                eventType = "match-request";
                notificationKind = "match-request";
                notificationPayload = new
                {
                    submissionId = job.SubmissionId,
                    mediaVersion = job.MediaVersion,
                    candidateListVersion = newListVersion,
                    attempt = job.Attempt,
                    outcome = response.Outcome.ToString(),
                    modelVersion = response.ModelVersion,
                    isMock = response.IsMock
                };
                break;

            case InferenceOutcomeKind.Detected:
                if (!hasPrimaryDetection || preparedCrop is null)
                {
                    // Corrupt/undecodable image or missing detection routes to admin Review;
                    // server-side approval gate will refuse publishing without detection+crop.
                    EnsureTransition(
                        StatusTransitions.CanTransition(PublicationStatus.Pending, PublicationStatus.Review)
                        && StatusTransitions.CanTransition(MatchStatus.NotChecked, MatchStatus.ManualReview),
                        "Invalid manual review transition.");
                    targetPub = nameof(PublicationStatus.Review);
                    targetMatch = nameof(MatchStatus.ManualReview);
                    eventKey = $"submission-analysis-result:{job.SubmissionId:N}:v{job.MediaVersion}";
                    eventType = "analysis-result";
                    notificationKind = "analysis-result";
                    notificationPayload = new
                    {
                        submissionId = job.SubmissionId,
                        mediaVersion = job.MediaVersion,
                        attempt = job.Attempt,
                        outcome = "ManualReview",
                        reason = preparedCrop is null ? "crop_unavailable" : "missing_primary_detection",
                        modelVersion = response.ModelVersion,
                        isMock = response.IsMock
                    };
                    break;
                }

                if (job.Latitude.HasValue && job.Longitude.HasValue)
                {
                    var measurement = BuildSubmissionMeasurement(job.Latitude.Value, job.Longitude.Value, job.AccuracyMeters, job.MeasuredAt, job.LocationSource);
                    var nearby = await _nearbyQuery.FindAsync(measurement, connection, transaction, cancellationToken);
                    if (nearby.Issues.Count > 0)
                    {
                        EnsureTransition(
                            StatusTransitions.CanTransition(MatchStatus.NotChecked, MatchStatus.CandidateFound)
                            && StatusTransitions.CanTransition(MatchStatus.CandidateFound, MatchStatus.AwaitingUser),
                            "Invalid candidate match transition.");

                        newListVersion = await InsertCandidateListAsync(
                            connection, transaction, job.SubmissionId, job.MediaVersion,
                            await NextListVersionAsync(connection, transaction, job.SubmissionId, cancellationToken),
                            nearby, visualScores, cancellationToken);

                        await WriteAuditLogAsync(
                            connection, transaction,
                            $"match-list-created:{job.SubmissionId:N}:l{newListVersion}",
                            null, "Submission", job.SubmissionId, "match-candidates-created", null,
                            null,
                            new { listVersion = newListVersion, nearbyCount = nearby.Issues.Count, shownCount = Math.Min(nearby.Issues.Count, CandidateRanking.MaxShown) },
                            cancellationToken);

                        targetPub = nameof(PublicationStatus.Pending);
                        targetMatch = nameof(MatchStatus.AwaitingUser);
                        eventKey = $"submission-match-request:{job.SubmissionId:N}:v{job.MediaVersion}:l{newListVersion}";
                        eventType = "match-request";
                        notificationKind = "match-request";
                        notificationPayload = new
                        {
                            submissionId = job.SubmissionId,
                            mediaVersion = job.MediaVersion,
                            candidateListVersion = newListVersion,
                            attempt = job.Attempt,
                            outcome = "AwaitingUser",
                            modelVersion = response.ModelVersion,
                            isMock = response.IsMock
                        };
                        break;
                    }
                }

                // Initial scan with zero candidates routes directly to admin approval (ADR-008 + ADR-009).
                EnsureTransition(
                    StatusTransitions.CanTransition(PublicationStatus.Pending, PublicationStatus.Review)
                    && StatusTransitions.CanTransition(MatchStatus.NotChecked, MatchStatus.NoCandidate),
                    "Invalid detected no-candidate transition.");
                targetPub = nameof(PublicationStatus.Review);
                targetMatch = nameof(MatchStatus.NoCandidate);
                eventKey = $"submission-analysis-result:{job.SubmissionId:N}:v{job.MediaVersion}";
                eventType = "analysis-result";
                notificationKind = "analysis-result";
                notificationPayload = new
                {
                    submissionId = job.SubmissionId,
                    mediaVersion = job.MediaVersion,
                    attempt = job.Attempt,
                    outcome = response.Outcome.ToString(),
                    modelVersion = response.ModelVersion,
                    isMock = response.IsMock
                };
                break;

            case InferenceOutcomeKind.NoDetection:
            case InferenceOutcomeKind.LowConfidence:
            case InferenceOutcomeKind.InvalidQuality:
                EnsureTransition(
                    StatusTransitions.CanTransition(PublicationStatus.Pending, PublicationStatus.Review)
                    && StatusTransitions.CanTransition(MatchStatus.NotChecked, MatchStatus.ManualReview),
                    "Invalid review transition.");
                targetPub = nameof(PublicationStatus.Review);
                targetMatch = nameof(MatchStatus.ManualReview);
                eventKey = $"submission-analysis-result:{job.SubmissionId:N}:v{job.MediaVersion}";
                eventType = "analysis-result";
                notificationKind = "analysis-result";
                notificationPayload = new
                {
                    submissionId = job.SubmissionId,
                    mediaVersion = job.MediaVersion,
                    attempt = job.Attempt,
                    outcome = response.Outcome.ToString(),
                    modelVersion = response.ModelVersion,
                    isMock = response.IsMock
                };
                break;

            default:
                throw new InvalidOperationException($"Unsupported outcome: {response.Outcome}");
        }

        await using (var updateSub = new NpgsqlCommand("""
            UPDATE submissions
            SET processing_status = 'Succeeded',
                publication_status = @pub,
                match_status = @match,
                candidate_list_version = @listVersion,
                updated_at = now()
            WHERE id = @subId AND current_media_version = @mv
            """, connection, transaction))
        {
            updateSub.Parameters.AddWithValue("pub", targetPub);
            updateSub.Parameters.AddWithValue("match", targetMatch);
            updateSub.Parameters.AddWithValue("listVersion", newListVersion);
            updateSub.Parameters.AddWithValue("subId", job.SubmissionId);
            updateSub.Parameters.AddWithValue("mv", job.MediaVersion);
            await updateSub.ExecuteNonQueryAsync(cancellationToken);
        }

        await EmitIdempotentNotificationAsync(
            connection,
            transaction,
            job.OwnerUserId,
            eventKey,
            eventType,
            notificationKind,
            job.SubmissionId,
            notificationPayload,
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> CompleteRescoreJobAsync(
        ClaimedAnalysisJob job,
        VisualScoreResponse? visualScores,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await AcquireFinalWriteLockAsync(connection, transaction, cancellationToken);

        await using (var completeJob = new NpgsqlCommand("""
            UPDATE jobs
            SET status = 'Succeeded', lease_owner = NULL, lease_expires_at = NULL,
                finished_at = now(), last_error_code = NULL, last_error_message = NULL, updated_at = now()
            WHERE id = @jobId AND status = 'Processing' AND lease_owner = @workerId
            """, connection, transaction))
        {
            completeJob.Parameters.AddWithValue("jobId", job.JobId);
            completeJob.Parameters.AddWithValue("workerId", job.LeaseOwner);
            if (await completeJob.ExecuteNonQueryAsync(cancellationToken) != 1)
            {
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }
        }

        // Load submission state; rescore only applies while still AwaitingUser on the same media version.
        int currentMediaVersion = 0;
        int currentListVersion = 0;
        string matchStatus = string.Empty;
        double? lat = null, lon = null, acc = null;
        DateTimeOffset? measuredAt = null;
        string? locSource = null;

        await using (var loadSub = new NpgsqlCommand("""
            SELECT current_media_version, candidate_list_version, match_status,
                   CASE WHEN location IS NOT NULL THEN ST_Y(location::geometry) ELSE NULL END,
                   CASE WHEN location IS NOT NULL THEN ST_X(location::geometry) ELSE NULL END,
                   location_accuracy_m, measured_at, location_source
            FROM submissions
            WHERE id = @subId
            FOR UPDATE
            """, connection, transaction))
        {
            loadSub.Parameters.AddWithValue("subId", job.SubmissionId);
            await using var reader = await loadSub.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                await transaction.CommitAsync(cancellationToken);
                return true;
            }

            currentMediaVersion = reader.GetInt32(0);
            currentListVersion = reader.GetInt32(1);
            matchStatus = reader.GetString(2);
            lat = reader.IsDBNull(3) ? null : reader.GetDouble(3);
            lon = reader.IsDBNull(4) ? null : reader.GetDouble(4);
            acc = reader.IsDBNull(5) ? null : reader.GetDouble(5);
            measuredAt = reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6);
            locSource = reader.IsDBNull(7) ? null : reader.GetString(7);
        }

        if (currentMediaVersion != job.MediaVersion || matchStatus != nameof(MatchStatus.AwaitingUser) || !lat.HasValue || !lon.HasValue)
        {
            await transaction.CommitAsync(cancellationToken);
            return true;
        }

        var measurement = BuildSubmissionMeasurement(lat.Value, lon.Value, acc, measuredAt, locSource);
        var nearby = await _nearbyQuery.FindAsync(measurement, connection, transaction, cancellationToken);
        var newFingerprint = CandidateSnapshot.ComputeFingerprint(nearby.Issues);
        var scoreMap = ToScoreMap(visualScores);
        var ranked = CandidateRanking.Rank(nearby.Issues, scoreMap);

        // Compare against current list so we only bump list_version when fingerprint or ranking/scores actually change.
        var existingFingerprint = await ReadListFingerprintAsync(connection, transaction, job.SubmissionId, currentListVersion, cancellationToken);
        var existingRows = await ReadRawCandidateRowsAsync(connection, transaction, job.SubmissionId, currentListVersion, cancellationToken);

        var unchanged = string.Equals(existingFingerprint, newFingerprint, StringComparison.Ordinal)
            && existingRows.Count == ranked.Count
            && existingRows.Zip(ranked).All(pair =>
                pair.First.Position == pair.Second.Position
                && pair.First.RoadIssueId == pair.Second.Issue.RoadIssueId.Value
                && NullableDoubleEquals(pair.First.VisualScore, pair.Second.VisualScore));

        if (!unchanged)
        {
            var nextVersion = await NextListVersionAsync(connection, transaction, job.SubmissionId, cancellationToken);
            await InsertCandidateListAsync(
                connection, transaction, job.SubmissionId, job.MediaVersion, nextVersion,
                nearby, visualScores, cancellationToken);

            await using (var updateSub = new NpgsqlCommand("""
                UPDATE submissions
                SET candidate_list_version = @listVersion, updated_at = now()
                WHERE id = @subId
                """, connection, transaction))
            {
                updateSub.Parameters.AddWithValue("listVersion", nextVersion);
                updateSub.Parameters.AddWithValue("subId", job.SubmissionId);
                await updateSub.ExecuteNonQueryAsync(cancellationToken);
            }

            await WriteAuditLogAsync(
                connection, transaction,
                $"match-list-rescored:{job.SubmissionId:N}:l{nextVersion}",
                null, "Submission", job.SubmissionId, "match-list-rescored", null,
                new { candidateListVersion = currentListVersion },
                new { candidateListVersion = nextVersion, shownCount = ranked.Count, scorePolicyVersion = visualScores?.PolicyVersion },
                cancellationToken);

            await EmitIdempotentNotificationAsync(
                connection, transaction, job.OwnerUserId,
                $"submission-match-request:{job.SubmissionId:N}:v{job.MediaVersion}:l{nextVersion}",
                "match-request", "match-request", job.SubmissionId,
                new { submissionId = job.SubmissionId, mediaVersion = job.MediaVersion, candidateListVersion = nextVersion, rescored = true },
                cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<NearbyIssuesResponse> GetNearbyRoadIssuesAsync(
        LocationMeasurement measurement,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var nearby = await _nearbyQuery.FindAsync(measurement, connection, null, cancellationToken);
        if (nearby.Issues.Count == 0)
        {
            return new NearbyIssuesResponse(nearby.PolicyVersion, locationPolicy.IsProvisional, nearby.RadiusMeters, nearby.WasTruncated, []);
        }

        var issueIds = nearby.Issues.Select(i => i.RoadIssueId.Value).ToArray();
        var details = await LoadPublicIssueDetailsAsync(connection, null, issueIds, cancellationToken);

        var items = new List<NearbyIssueSummary>(nearby.Issues.Count);
        foreach (var issue in nearby.Issues)
        {
            if (!details.TryGetValue(issue.RoadIssueId.Value, out var detail))
                continue;

            var canConfirm = locationPolicy.CheckProximity(measurement, issue.DistanceMeters, now) == ProximityResult.Accepted;
            items.Add(new NearbyIssueSummary(
                issue.RoadIssueId.Value,
                detail.ReportId,
                issue.Version,
                detail.Status,
                detail.Latitude,
                detail.Longitude,
                issue.DistanceMeters,
                detail.ApprovedCropAssetId,
                detail.ObserverCount,
                canConfirm));
        }

        return new NearbyIssuesResponse(nearby.PolicyVersion, locationPolicy.IsProvisional, nearby.RadiusMeters, nearby.WasTruncated, items);
    }

    public async Task<SubmissionMatchesView?> GetSubmissionMatchesAsync(Guid submissionId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        string processingStatus, publicationStatus, matchStatus;
        int listVersion;

        await using (var cmd = new NpgsqlCommand("""
            SELECT processing_status, publication_status, match_status, candidate_list_version
            FROM submissions
            WHERE id = @id
            """, connection))
        {
            cmd.Parameters.AddWithValue("id", submissionId);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            processingStatus = reader.GetString(0);
            publicationStatus = reader.GetString(1);
            matchStatus = reader.GetString(2);
            listVersion = reader.GetInt32(3);
        }

        var candidates = listVersion > 0
            ? await LoadCandidateViewsAsync(connection, null, submissionId, listVersion, cancellationToken)
            : [];

        var requiresEmpty = matchStatus == nameof(MatchStatus.AwaitingUser) && listVersion > 0 && candidates.Count == 0;
        return new SubmissionMatchesView(
            submissionId,
            processingStatus,
            publicationStatus,
            matchStatus,
            listVersion,
            requiresEmpty,
            candidates);
    }

    public async Task<MatchDecisionResult> SubmitMatchDecisionAsync(SubmitMatchDecision decision, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await AcquireFinalWriteLockAsync(connection, transaction, cancellationToken);

        // 1) Check idempotency key first for replay or conflict.
        await using (var idemCmd = new NpgsqlCommand("""
            SELECT md.submission_id, md.candidate_list_version, md.decision_kind, md.selected_road_issue_id,
                   s.match_status, s.publication_status, o.id
            FROM match_decisions md
            JOIN submissions s ON s.id = md.submission_id
            LEFT JOIN observations o ON o.road_issue_id = md.selected_road_issue_id AND o.user_id = md.user_id
            WHERE md.user_id = @userId AND md.idempotency_key = @key
            LIMIT 1
            """, connection, transaction))
        {
            idemCmd.Parameters.AddWithValue("userId", decision.UserId);
            idemCmd.Parameters.AddWithValue("key", decision.IdempotencyKey);
            await using var reader = await idemCmd.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                var prevSubId = reader.GetGuid(0);
                var prevListVersion = reader.GetInt32(1);
                var prevKind = reader.GetString(2);
                var prevSelected = reader.IsDBNull(3) ? (Guid?)null : reader.GetGuid(3);
                var currentMatchStatus = reader.GetString(4);
                var currentPubStatus = reader.GetString(5);
                var obsId = reader.IsDBNull(6) ? (Guid?)null : reader.GetGuid(6);
                await reader.CloseAsync();

                if (prevSubId == decision.SubmissionId
                    && prevListVersion == decision.CandidateListVersion
                    && string.Equals(prevKind, decision.DecisionKind, StringComparison.Ordinal)
                    && prevSelected == decision.SelectedRoadIssueId)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return new MatchDecisionResult(
                        MatchDecisionResultKind.Replayed,
                        prevSubId,
                        prevListVersion,
                        prevKind,
                        prevSelected,
                        currentMatchStatus,
                        currentPubStatus,
                        obsId);
                }

                await transaction.RollbackAsync(cancellationToken);
                return new MatchDecisionResult(
                    MatchDecisionResultKind.Conflict,
                    ErrorCode: "idempotency_conflict",
                    ErrorMessage: "Idempotency-Key was already used for a different match decision.");
            }
        }

        // 2) Load & lock submission, verify owner.
        var sub = await LoadSubmissionForUpdateAsync(connection, transaction, decision.SubmissionId, cancellationToken);
        if (sub is null || sub.OwnerUserId != decision.UserId)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new MatchDecisionResult(MatchDecisionResultKind.NotFound);
        }

        if (sub.ProcessingStatus != nameof(ProcessingStatus.Succeeded) || sub.MatchStatus != nameof(MatchStatus.AwaitingUser))
        {
            await transaction.RollbackAsync(cancellationToken);
            return new MatchDecisionResult(
                MatchDecisionResultKind.NotAwaitingUser,
                SubmissionId: sub.Id,
                CandidateListVersion: sub.CandidateListVersion,
                MatchStatus: sub.MatchStatus,
                PublicationStatus: sub.PublicationStatus,
                ErrorCode: "not_awaiting_user_decision",
                ErrorMessage: $"Submission is currently in match status '{sub.MatchStatus}' and is not awaiting a user match decision.");
        }

        // 3) Re-query active nearby published issues under ADR-006 lock to detect any concurrent change!
        NearbyIssues? liveNearby = null;
        string liveFingerprint = string.Empty;
        if (sub.Latitude.HasValue && sub.Longitude.HasValue)
        {
            var measurement = BuildSubmissionMeasurement(sub.Latitude.Value, sub.Longitude.Value, sub.AccuracyMeters, sub.MeasuredAt, sub.LocationSource);
            liveNearby = await _nearbyQuery.FindAsync(measurement, connection, transaction, cancellationToken);
            liveFingerprint = CandidateSnapshot.ComputeFingerprint(liveNearby.Issues);
        }

        var storedFingerprint = sub.CandidateListVersion > 0
            ? await ReadListFingerprintAsync(connection, transaction, sub.Id, sub.CandidateListVersion, cancellationToken)
            : string.Empty;

        var liveChanged = sub.CandidateListVersion <= 0
            || !string.Equals(storedFingerprint, liveFingerprint, StringComparison.Ordinal);

        if (decision.CandidateListVersion != sub.CandidateListVersion || liveChanged)
        {
            var activeListVersion = sub.CandidateListVersion;
            var rescoreQueued = false;

            if (liveChanged)
            {
                EnsureTransition(
                    StatusTransitions.CanTransition(MatchStatus.AwaitingUser, MatchStatus.CandidateFound)
                    && StatusTransitions.CanTransition(MatchStatus.CandidateFound, MatchStatus.AwaitingUser),
                    "Invalid stale refresh transition.");

                activeListVersion = await NextListVersionAsync(connection, transaction, sub.Id, cancellationToken);
                var nearbyToWrite = liveNearby ?? new NearbyIssues([], locationPolicy.CandidateMaxRadiusMeters, false, locationPolicy.Version);
                await InsertCandidateListAsync(
                    connection, transaction, sub.Id, sub.CurrentMediaVersion, activeListVersion,
                    nearbyToWrite, null, cancellationToken);

                await using (var updateSub = new NpgsqlCommand("""
                    UPDATE submissions
                    SET candidate_list_version = @listVersion,
                        match_status = 'AwaitingUser',
                        publication_status = 'Pending',
                        updated_at = now()
                    WHERE id = @subId
                    """, connection, transaction))
                {
                    updateSub.Parameters.AddWithValue("listVersion", activeListVersion);
                    updateSub.Parameters.AddWithValue("subId", sub.Id);
                    await updateSub.ExecuteNonQueryAsync(cancellationToken);
                }

                if (nearbyToWrite.Issues.Count > 0)
                {
                    rescoreQueued = await EnqueueRescoreJobAsync(connection, transaction, sub.Id, sub.CurrentMediaVersion, activeListVersion, cancellationToken);
                }

                await WriteAuditLogAsync(
                    connection, transaction,
                    $"match-decision-stale:{sub.Id:N}:req{decision.CandidateListVersion}:new{activeListVersion}",
                    decision.UserId, "Submission", sub.Id, "match-decision-rejected-stale", null,
                    new { submittedListVersion = decision.CandidateListVersion, storedListVersion = sub.CandidateListVersion },
                    new { candidateListVersion = activeListVersion, candidateCount = Math.Min(nearbyToWrite.Issues.Count, CandidateRanking.MaxShown), rescoreQueued },
                    cancellationToken);

                await EmitIdempotentNotificationAsync(
                    connection, transaction, sub.OwnerUserId,
                    $"submission-match-request:{sub.Id:N}:v{sub.CurrentMediaVersion}:l{activeListVersion}",
                    "match-request", "match-request", sub.Id,
                    new
                    {
                        submissionId = sub.Id,
                        mediaVersion = sub.CurrentMediaVersion,
                        candidateListVersion = activeListVersion,
                        staleRefresh = true,
                        requiresEmptyConfirmation = nearbyToWrite.Issues.Count == 0
                    },
                    cancellationToken);
            }

            var freshCandidates = await LoadCandidateViewsAsync(connection, transaction, sub.Id, activeListVersion, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new MatchDecisionResult(
                MatchDecisionResultKind.StaleCandidateList,
                SubmissionId: sub.Id,
                CandidateListVersion: activeListVersion,
                MatchStatus: nameof(MatchStatus.AwaitingUser),
                PublicationStatus: nameof(PublicationStatus.Pending),
                RequiresEmptyConfirmation: freshCandidates.Count == 0,
                RescoreQueued: rescoreQueued,
                CurrentCandidates: freshCandidates,
                ErrorCode: "stale_candidate_list",
                ErrorMessage: freshCandidates.Count == 0
                    ? "Candidate list became empty; confirm creating a new report against the refreshed empty list."
                    : "Candidate list is stale; review the refreshed candidates and submit a new decision.");
        }

        // 4) Candidate list is fresh! Verify selected candidate belongs to this list version.
        if (decision.DecisionKind == "selected")
        {
            await using var verifyCandidate = new NpgsqlCommand("""
                SELECT 1
                FROM match_candidates
                WHERE submission_id = @subId AND list_version = @listVersion AND road_issue_id = @issueId
                """, connection, transaction);
            verifyCandidate.Parameters.AddWithValue("subId", sub.Id);
            verifyCandidate.Parameters.AddWithValue("listVersion", decision.CandidateListVersion);
            verifyCandidate.Parameters.AddWithValue("issueId", decision.SelectedRoadIssueId!.Value);
            if (await verifyCandidate.ExecuteScalarAsync(cancellationToken) is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return new MatchDecisionResult(
                    MatchDecisionResultKind.InvalidCandidate,
                    SubmissionId: sub.Id,
                    CandidateListVersion: sub.CandidateListVersion,
                    ErrorCode: "candidate_not_in_list",
                    ErrorMessage: "Selected road issue is not part of the current candidate list.");
            }
        }

        // 5) Record explicit user decision.
        await using (var insertDecision = new NpgsqlCommand("""
            INSERT INTO match_decisions(id, submission_id, candidate_list_version, user_id, idempotency_key, selected_road_issue_id, decision_kind)
            VALUES (@id, @subId, @listVersion, @userId, @key, @selectedIssueId, @kind)
            """, connection, transaction))
        {
            insertDecision.Parameters.AddWithValue("id", Guid.NewGuid());
            insertDecision.Parameters.AddWithValue("subId", sub.Id);
            insertDecision.Parameters.AddWithValue("listVersion", decision.CandidateListVersion);
            insertDecision.Parameters.AddWithValue("userId", decision.UserId);
            insertDecision.Parameters.AddWithValue("key", decision.IdempotencyKey);
            insertDecision.Parameters.AddWithValue("selectedIssueId", (object?)decision.SelectedRoadIssueId ?? DBNull.Value);
            insertDecision.Parameters.AddWithValue("kind", decision.DecisionKind);
            await insertDecision.ExecuteNonQueryAsync(cancellationToken);
        }

        if (decision.DecisionKind == "selected")
        {
            EnsureTransition(
                StatusTransitions.CanTransition(MatchStatus.AwaitingUser, MatchStatus.LinkedExisting)
                && StatusTransitions.CanTransition(PublicationStatus.Pending, PublicationStatus.Review),
                "Invalid link transition.");

            var targetIssueId = decision.SelectedRoadIssueId!.Value;
            var obsId = await InsertSubmissionObservationIdempotentAsync(
                connection, transaction,
                targetIssueId, sub.OwnerUserId, sub.Id,
                $"photo-match:{sub.Id:N}:l{decision.CandidateListVersion}",
                "photo-match",
                sub.Latitude, sub.Longitude, sub.MeasuredAt ?? sub.CapturedAt ?? sub.CreatedAt, sub.AccuracyMeters ?? 0,
                cancellationToken);

            // Linked crop stays private until admin approves (ADR-009).
            await using (var updateSub = new NpgsqlCommand("""
                UPDATE submissions
                SET match_status = 'LinkedExisting',
                    publication_status = 'Review',
                    linked_road_issue_id = @issueId,
                    updated_at = now()
                WHERE id = @subId
                """, connection, transaction))
            {
                updateSub.Parameters.AddWithValue("issueId", targetIssueId);
                updateSub.Parameters.AddWithValue("subId", sub.Id);
                await updateSub.ExecuteNonQueryAsync(cancellationToken);
            }

            await WriteAuditLogAsync(
                connection, transaction,
                $"match-decision-applied:{sub.Id:N}:l{decision.CandidateListVersion}",
                decision.UserId, "Submission", sub.Id, "match-decision-linked-existing", null,
                new { matchStatus = sub.MatchStatus, publicationStatus = sub.PublicationStatus },
                new { matchStatus = nameof(MatchStatus.LinkedExisting), publicationStatus = nameof(PublicationStatus.Review), linkedRoadIssueId = targetIssueId, observationId = obsId },
                cancellationToken);

            await EmitIdempotentNotificationAsync(
                connection, transaction, sub.OwnerUserId,
                $"submission-linked:{sub.Id:N}:l{decision.CandidateListVersion}",
                "analysis-result", "analysis-result", sub.Id,
                new { submissionId = sub.Id, outcome = "LinkedExisting", roadIssueId = targetIssueId },
                cancellationToken);

            await transaction.CommitAsync(cancellationToken);
            return new MatchDecisionResult(
                MatchDecisionResultKind.Applied,
                sub.Id,
                decision.CandidateListVersion,
                "selected",
                targetIssueId,
                nameof(MatchStatus.LinkedExisting),
                nameof(PublicationStatus.Review),
                obsId);
        }
        else
        {
            // User chose "none": route to admin approval (ADR-009: never auto-publish).
            EnsureTransition(
                StatusTransitions.CanTransition(MatchStatus.AwaitingUser, MatchStatus.ConfirmedDifferent)
                && StatusTransitions.CanTransition(PublicationStatus.Pending, PublicationStatus.Review),
                "Invalid confirmed-different transition.");

            await using (var updateSub = new NpgsqlCommand("""
                UPDATE submissions
                SET match_status = 'ConfirmedDifferent',
                    publication_status = 'Review',
                    updated_at = now()
                WHERE id = @subId
                """, connection, transaction))
            {
                updateSub.Parameters.AddWithValue("subId", sub.Id);
                await updateSub.ExecuteNonQueryAsync(cancellationToken);
            }

            await WriteAuditLogAsync(
                connection, transaction,
                $"match-decision-applied:{sub.Id:N}:l{decision.CandidateListVersion}",
                decision.UserId, "Submission", sub.Id, "match-decision-confirmed-different", null,
                new { matchStatus = sub.MatchStatus, publicationStatus = sub.PublicationStatus },
                new { matchStatus = nameof(MatchStatus.ConfirmedDifferent), publicationStatus = nameof(PublicationStatus.Review) },
                cancellationToken);

            await EmitIdempotentNotificationAsync(
                connection, transaction, sub.OwnerUserId,
                $"submission-confirmed-different:{sub.Id:N}:l{decision.CandidateListVersion}",
                "analysis-result", "analysis-result", sub.Id,
                new { submissionId = sub.Id, outcome = "ConfirmedDifferent", awaitingAdminApproval = true },
                cancellationToken);

            await transaction.CommitAsync(cancellationToken);
            return new MatchDecisionResult(
                MatchDecisionResultKind.Applied,
                sub.Id,
                decision.CandidateListVersion,
                "none",
                null,
                nameof(MatchStatus.ConfirmedDifferent),
                nameof(PublicationStatus.Review));
        }
    }

    public async Task<AdminApprovalResult> ApproveSubmissionAsync(AdminApproveSubmission approval, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await AcquireFinalWriteLockAsync(connection, transaction, cancellationToken);

        // 1) Check idempotency in review_actions.
        await using (var idemCmd = new NpgsqlCommand("""
            SELECT ra.submission_id, ra.action, s.linked_road_issue_id, s.publication_status, s.match_status,
                   r.id, ma.id, ra.request_hash
            FROM review_actions ra
            JOIN submissions s ON s.id = ra.submission_id
            LEFT JOIN reports r ON r.road_issue_id = s.linked_road_issue_id AND r.is_current
            LEFT JOIN media_assets ma ON ma.submission_id = s.id AND ma.version = s.current_media_version AND ma.kind = 'public-crop'
            WHERE ra.admin_user_id = @adminId AND ra.idempotency_key = @key
            LIMIT 1
            """, connection, transaction))
        {
            idemCmd.Parameters.AddWithValue("adminId", approval.AdminUserId);
            idemCmd.Parameters.AddWithValue("key", approval.IdempotencyKey);
            await using var reader = await idemCmd.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                var prevSubId = reader.GetGuid(0);
                var prevAction = reader.GetString(1);
                var prevIssueId = reader.IsDBNull(2) ? (Guid?)null : reader.GetGuid(2);
                var prevPub = reader.GetString(3);
                var prevMatch = reader.GetString(4);
                var prevReportId = reader.IsDBNull(5) ? (Guid?)null : reader.GetGuid(5);
                var prevCropId = reader.IsDBNull(6) ? (Guid?)null : reader.GetGuid(6);
                // Without a stored hash a repeat cannot be proven identical, so it is treated as a conflict.
                var sameRequest = !reader.IsDBNull(7) && reader.GetString(7) == ApprovalHash(approval);
                await reader.CloseAsync();

                if (prevSubId == approval.SubmissionId && prevAction == "approve" && sameRequest)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return new AdminApprovalResult(
                        AdminApprovalResultKind.Replayed,
                        prevSubId,
                        prevIssueId,
                        prevReportId,
                        prevCropId,
                        prevPub,
                        prevMatch);
                }

                await transaction.RollbackAsync(cancellationToken);
                return new AdminApprovalResult(
                    AdminApprovalResultKind.Conflict,
                    ErrorCode: "idempotency_conflict",
                    ErrorMessage: "Idempotency-Key was already used for a different review action.");
            }
        }

        // 2) Load & lock submission.
        var sub = await LoadSubmissionForUpdateAsync(connection, transaction, approval.SubmissionId, cancellationToken);
        if (sub is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new AdminApprovalResult(AdminApprovalResultKind.NotFound);
        }

        if (sub.PublicationStatus == nameof(PublicationStatus.Published))
        {
            await transaction.RollbackAsync(cancellationToken);
            return new AdminApprovalResult(
                AdminApprovalResultKind.Conflict,
                SubmissionId: sub.Id,
                RoadIssueId: sub.LinkedRoadIssueId,
                PublicationStatus: sub.PublicationStatus,
                MatchStatus: sub.MatchStatus,
                ErrorCode: "already_published",
                ErrorMessage: "Submission is already published.");
        }

        if (sub.PublicationStatus == nameof(PublicationStatus.Rejected))
        {
            await transaction.RollbackAsync(cancellationToken);
            return new AdminApprovalResult(
                AdminApprovalResultKind.Conflict,
                SubmissionId: sub.Id,
                PublicationStatus: sub.PublicationStatus,
                MatchStatus: sub.MatchStatus,
                ErrorCode: "submission_rejected",
                ErrorMessage: "Rejected submission cannot be approved.");
        }

        if (sub.CurrentMediaVersion != approval.MediaVersion)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new AdminApprovalResult(
                AdminApprovalResultKind.Conflict,
                SubmissionId: sub.Id,
                PublicationStatus: sub.PublicationStatus,
                MatchStatus: sub.MatchStatus,
                ErrorCode: "media_changed",
                ErrorMessage: "The submission has a newer photo than the one that was reviewed.");
        }

        if (sub.ProcessingStatus != nameof(ProcessingStatus.Succeeded))
        {
            await transaction.RollbackAsync(cancellationToken);
            return new AdminApprovalResult(
                AdminApprovalResultKind.Conflict,
                SubmissionId: sub.Id,
                PublicationStatus: sub.PublicationStatus,
                MatchStatus: sub.MatchStatus,
                ErrorCode: "analysis_not_succeeded",
                ErrorMessage: "Submission analysis has not succeeded.");
        }

        if (sub.MatchStatus == nameof(MatchStatus.AwaitingUser))
        {
            await transaction.RollbackAsync(cancellationToken);
            return new AdminApprovalResult(
                AdminApprovalResultKind.Conflict,
                SubmissionId: sub.Id,
                PublicationStatus: sub.PublicationStatus,
                MatchStatus: sub.MatchStatus,
                CandidateListVersion: sub.CandidateListVersion,
                ErrorCode: "awaiting_user_decision",
                ErrorMessage: "Submission is awaiting an explicit user match decision before approval.");
        }

        // 3) Server-side gate: primary detection AND non-blocked public-crop asset MUST exist (ADR-009).
        Guid? primaryDetectionId;
        await using (var detCmd = new NpgsqlCommand("""
            SELECT d.id
            FROM detections d
            JOIN analysis_runs ar ON ar.id = d.analysis_run_id
            WHERE ar.submission_id = @subId
              AND ar.media_version = @mv
              AND ar.processing_status = 'Succeeded'
              AND d.is_primary = true
            ORDER BY ar.attempt DESC
            LIMIT 1
            """, connection, transaction))
        {
            detCmd.Parameters.AddWithValue("subId", sub.Id);
            detCmd.Parameters.AddWithValue("mv", sub.CurrentMediaVersion);
            primaryDetectionId = await detCmd.ExecuteScalarAsync(cancellationToken) as Guid?;
        }

        if (primaryDetectionId is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new AdminApprovalResult(
                AdminApprovalResultKind.ValidationFailed,
                SubmissionId: sub.Id,
                ErrorCode: "missing_primary_detection",
                ErrorMessage: "Submission has no primary detection and cannot be approved for publication.");
        }

        Guid? cropAssetId = null;
        string? cropVisibility = null;
        await using (var cropCmd = new NpgsqlCommand("""
            SELECT id, visibility
            FROM media_assets
            WHERE submission_id = @subId AND version = @mv AND kind = 'public-crop'
            LIMIT 1
            """, connection, transaction))
        {
            cropCmd.Parameters.AddWithValue("subId", sub.Id);
            cropCmd.Parameters.AddWithValue("mv", sub.CurrentMediaVersion);
            await using var reader = await cropCmd.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                cropAssetId = reader.GetGuid(0);
                cropVisibility = reader.GetString(1);
            }
        }

        if (cropAssetId is null || cropVisibility == "blocked")
        {
            await transaction.RollbackAsync(cancellationToken);
            return new AdminApprovalResult(
                AdminApprovalResultKind.ValidationFailed,
                SubmissionId: sub.Id,
                ErrorCode: "missing_crop_asset",
                ErrorMessage: "Submission has no approvable EXIF-free crop asset and cannot be published.");
        }

        // 4) LinkedExisting: approve crop visibility only; do not create a duplicate RoadIssue (ADR-009).
        if (sub.MatchStatus == nameof(MatchStatus.LinkedExisting) && sub.LinkedRoadIssueId.HasValue)
        {
            await using (var active = new NpgsqlCommand("""
                SELECT EXISTS(SELECT 1 FROM road_issues ri JOIN reports r ON r.road_issue_id=ri.id
                  WHERE ri.id=@id AND ri.status IN ('New','Investigating') AND r.is_current AND r.visibility='public')
                """, connection, transaction))
            {
                active.Parameters.AddWithValue("id", sub.LinkedRoadIssueId.Value);
                if (!(bool)(await active.ExecuteScalarAsync(cancellationToken))!)
                    return new AdminApprovalResult(AdminApprovalResultKind.Conflict, SubmissionId: sub.Id,
                        ErrorCode: "inactive_target", ErrorMessage: "Linked road issue is no longer active.");
            }
            EnsureTransition(
                StatusTransitions.CanTransition(Enum.Parse<PublicationStatus>(sub.PublicationStatus), PublicationStatus.Published),
                "Invalid publication transition for linked submission.");

            await using (var approveCrop = new NpgsqlCommand("""
                UPDATE media_assets SET visibility = 'public-approved' WHERE id = @cropId
                """, connection, transaction))
            {
                approveCrop.Parameters.AddWithValue("cropId", cropAssetId.Value);
                await approveCrop.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var updateSub = new NpgsqlCommand("""
                UPDATE submissions SET publication_status = 'Published', rephoto_requested = false, updated_at = now() WHERE id = @subId
                """, connection, transaction))
            {
                updateSub.Parameters.AddWithValue("subId", sub.Id);
                await updateSub.ExecuteNonQueryAsync(cancellationToken);
            }

            await InsertReviewActionAsync(connection, transaction, approval, cancellationToken);
            await WriteAuditLogAsync(
                connection, transaction,
                $"admin-approve-linked:{sub.Id:N}:v{sub.CurrentMediaVersion}:{approval.AdminUserId:N}:{approval.IdempotencyKey}",
                approval.AdminUserId, "Submission", sub.Id, "approve-linked-crop", approval.Reason,
                new { publicationStatus = sub.PublicationStatus, cropVisibility },
                new { publicationStatus = nameof(PublicationStatus.Published), cropVisibility = "public-approved", linkedRoadIssueId = sub.LinkedRoadIssueId },
                cancellationToken);

            await EmitIdempotentNotificationAsync(
                connection, transaction, sub.OwnerUserId,
                $"submission-published:{sub.Id:N}:v{sub.CurrentMediaVersion}:{approval.AdminUserId:N}:{approval.IdempotencyKey}",
                "analysis-result", "analysis-result", sub.Id,
                new { submissionId = sub.Id, outcome = "LinkedCropApproved", roadIssueId = sub.LinkedRoadIssueId },
                cancellationToken);

            Guid? existingReportId;
            await using (var repCmd = new NpgsqlCommand("SELECT id FROM reports WHERE road_issue_id = @issueId AND is_current LIMIT 1", connection, transaction))
            {
                repCmd.Parameters.AddWithValue("issueId", sub.LinkedRoadIssueId.Value);
                existingReportId = await repCmd.ExecuteScalarAsync(cancellationToken) as Guid?;
            }

            await transaction.CommitAsync(cancellationToken);
            return new AdminApprovalResult(
                AdminApprovalResultKind.Approved,
                sub.Id,
                sub.LinkedRoadIssueId,
                existingReportId,
                cropAssetId,
                nameof(PublicationStatus.Published),
                sub.MatchStatus);
        }

        // 5) New RoadIssue publication requires valid coordinates.
        if (!sub.Latitude.HasValue || !sub.Longitude.HasValue)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new AdminApprovalResult(
                AdminApprovalResultKind.ValidationFailed,
                SubmissionId: sub.Id,
                ErrorCode: "missing_location",
                ErrorMessage: "Submission has no coordinates and cannot create a published road issue.");
        }

        // 6) ADR-006 + ADR-009: re-check active nearby published candidates under lock before creating RoadIssue!
        var measurement = BuildSubmissionMeasurement(sub.Latitude.Value, sub.Longitude.Value, sub.AccuracyMeters, sub.MeasuredAt, sub.LocationSource);
        var nearby = await _nearbyQuery.FindAsync(measurement, connection, transaction, cancellationToken);
        var currentFingerprint = CandidateSnapshot.ComputeFingerprint(nearby.Issues);

        var expectedFingerprint = sub.MatchStatus == nameof(MatchStatus.ConfirmedDifferent) && sub.CandidateListVersion > 0
            ? await ReadListFingerprintAsync(connection, transaction, sub.Id, sub.CandidateListVersion, cancellationToken)
            : string.Empty;

        if (!string.Equals(currentFingerprint, expectedFingerprint, StringComparison.Ordinal))
        {
            var fromMatch = Enum.Parse<MatchStatus>(sub.MatchStatus);
            var fromPub = Enum.Parse<PublicationStatus>(sub.PublicationStatus);
            EnsureTransition(
                StatusTransitions.CanTransition(fromMatch, MatchStatus.CandidateFound)
                && StatusTransitions.CanTransition(MatchStatus.CandidateFound, MatchStatus.AwaitingUser)
                && StatusTransitions.CanTransition(fromPub, PublicationStatus.Pending),
                $"Invalid transition from {sub.MatchStatus}/{sub.PublicationStatus} back to AwaitingUser/Pending.");

            var nextListVersion = await NextListVersionAsync(connection, transaction, sub.Id, cancellationToken);
            await InsertCandidateListAsync(
                connection, transaction, sub.Id, sub.CurrentMediaVersion, nextListVersion,
                nearby, null, cancellationToken);

            await using (var bounceSub = new NpgsqlCommand("""
                UPDATE submissions
                SET publication_status = 'Pending',
                    match_status = 'AwaitingUser',
                    candidate_list_version = @listVersion,
                    updated_at = now()
                WHERE id = @subId
                """, connection, transaction))
            {
                bounceSub.Parameters.AddWithValue("listVersion", nextListVersion);
                bounceSub.Parameters.AddWithValue("subId", sub.Id);
                await bounceSub.ExecuteNonQueryAsync(cancellationToken);
            }

            var rescoreQueued = nearby.Issues.Count > 0
                && await EnqueueRescoreJobAsync(connection, transaction, sub.Id, sub.CurrentMediaVersion, nextListVersion, cancellationToken);

            await WriteAuditLogAsync(
                connection, transaction,
                $"admin-approve-blocked-candidates:{sub.Id:N}:l{nextListVersion}",
                approval.AdminUserId, "Submission", sub.Id, "approve-blocked-candidates-changed", approval.Reason,
                new { matchStatus = sub.MatchStatus, publicationStatus = sub.PublicationStatus, candidateListVersion = sub.CandidateListVersion },
                new { matchStatus = nameof(MatchStatus.AwaitingUser), publicationStatus = nameof(PublicationStatus.Pending), candidateListVersion = nextListVersion, candidateCount = Math.Min(nearby.Issues.Count, CandidateRanking.MaxShown), rescoreQueued },
                cancellationToken);

            await EmitIdempotentNotificationAsync(
                connection, transaction, sub.OwnerUserId,
                $"submission-match-request:{sub.Id:N}:v{sub.CurrentMediaVersion}:l{nextListVersion}",
                "match-request", "match-request", sub.Id,
                new
                {
                    submissionId = sub.Id,
                    mediaVersion = sub.CurrentMediaVersion,
                    candidateListVersion = nextListVersion,
                    triggeredByApprovalGate = true,
                    requiresEmptyConfirmation = nearby.Issues.Count == 0
                },
                cancellationToken);

            var freshCandidates = await LoadCandidateViewsAsync(connection, transaction, sub.Id, nextListVersion, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new AdminApprovalResult(
                AdminApprovalResultKind.CandidatesChanged,
                SubmissionId: sub.Id,
                PublicationStatus: nameof(PublicationStatus.Pending),
                MatchStatus: nameof(MatchStatus.AwaitingUser),
                CandidateListVersion: nextListVersion,
                RequiresEmptyConfirmation: freshCandidates.Count == 0,
                RescoreQueued: rescoreQueued,
                CurrentCandidates: freshCandidates,
                ErrorCode: "candidates_changed",
                ErrorMessage: "Nearby active candidates changed; publication aborted and refreshed candidate list returned to the user.");
        }

        // 7) All gates passed! Promote crop, create RoadIssue + public Report + initial owner Observation.
        EnsureTransition(
            StatusTransitions.CanTransition(Enum.Parse<PublicationStatus>(sub.PublicationStatus), PublicationStatus.Published),
            "Invalid publication transition.");

        await using (var approveCrop = new NpgsqlCommand("""
            UPDATE media_assets SET visibility = 'public-approved' WHERE id = @cropId
            """, connection, transaction))
        {
            approveCrop.Parameters.AddWithValue("cropId", cropAssetId.Value);
            await approveCrop.ExecuteNonQueryAsync(cancellationToken);
        }

        var roadIssueId = Guid.NewGuid();
        var reportId = Guid.NewGuid();

        await using (var insertIssue = new NpgsqlCommand("""
            INSERT INTO road_issues(id, created_from_submission_id, status, version, location)
            VALUES (@id, @subId, 'New', 1, ST_SetSRID(ST_MakePoint(@lon, @lat), 4326)::geography)
            """, connection, transaction))
        {
            insertIssue.Parameters.AddWithValue("id", roadIssueId);
            insertIssue.Parameters.AddWithValue("subId", sub.Id);
            insertIssue.Parameters.AddWithValue("lon", NpgsqlDbType.Double, sub.Longitude.Value);
            insertIssue.Parameters.AddWithValue("lat", NpgsqlDbType.Double, sub.Latitude.Value);
            await insertIssue.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var insertReport = new NpgsqlCommand("""
            INSERT INTO reports(id, road_issue_id, version, is_current, visibility, location, safe_media_asset_id, published_at)
            VALUES (@id, @issueId, 1, true, 'public', ST_SetSRID(ST_MakePoint(@lon, @lat), 4326)::geography, @cropId, now())
            """, connection, transaction))
        {
            insertReport.Parameters.AddWithValue("id", reportId);
            insertReport.Parameters.AddWithValue("issueId", roadIssueId);
            insertReport.Parameters.AddWithValue("lon", NpgsqlDbType.Double, sub.Longitude.Value);
            insertReport.Parameters.AddWithValue("lat", NpgsqlDbType.Double, sub.Latitude.Value);
            insertReport.Parameters.AddWithValue("cropId", cropAssetId.Value);
            await insertReport.ExecuteNonQueryAsync(cancellationToken);
        }

        await InsertSubmissionObservationIdempotentAsync(
            connection, transaction,
            roadIssueId, sub.OwnerUserId, sub.Id,
            $"initial-report:{sub.Id:N}:{approval.AdminUserId:N}:{approval.IdempotencyKey}",
            "initial-report",
            sub.Latitude, sub.Longitude, sub.MeasuredAt ?? sub.CapturedAt ?? sub.CreatedAt, sub.AccuracyMeters ?? 0,
            cancellationToken);

        await using (var updateSub = new NpgsqlCommand("""
            UPDATE submissions
            SET publication_status = 'Published',
                linked_road_issue_id = @issueId,
                rephoto_requested = false,
                updated_at = now()
            WHERE id = @subId
            """, connection, transaction))
        {
            updateSub.Parameters.AddWithValue("issueId", roadIssueId);
            updateSub.Parameters.AddWithValue("subId", sub.Id);
            await updateSub.ExecuteNonQueryAsync(cancellationToken);
        }

        await InsertReviewActionAsync(connection, transaction, approval, cancellationToken);
        await WriteAuditLogAsync(
            connection, transaction,
            $"admin-approve-publish:{sub.Id:N}:v{sub.CurrentMediaVersion}:{approval.AdminUserId:N}:{approval.IdempotencyKey}",
            approval.AdminUserId, "Submission", sub.Id, "approve-publish", approval.Reason,
            new { publicationStatus = sub.PublicationStatus, matchStatus = sub.MatchStatus, cropVisibility },
            new { publicationStatus = nameof(PublicationStatus.Published), roadIssueId, reportId, cropAssetId = cropAssetId.Value, cropVisibility = "public-approved" },
            cancellationToken);

        await EmitIdempotentNotificationAsync(
            connection, transaction, sub.OwnerUserId,
            $"submission-published:{sub.Id:N}:v{sub.CurrentMediaVersion}:{approval.AdminUserId:N}:{approval.IdempotencyKey}",
            "analysis-result", "analysis-result", sub.Id,
            new { submissionId = sub.Id, outcome = "Published", roadIssueId, reportId },
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return new AdminApprovalResult(
            AdminApprovalResultKind.Approved,
            sub.Id,
            roadIssueId,
            reportId,
            cropAssetId,
            nameof(PublicationStatus.Published),
            sub.MatchStatus);
    }

    // A new photo resets the submission's current list to 0 while older lists stay as history, so numbering
    // continues from the highest stored list instead of the current one.
    private static async Task<int> NextListVersionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid submissionId,
        CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT COALESCE(max(list_version), 0) + 1 FROM match_candidate_lists WHERE submission_id = @subId",
            connection, transaction);
        cmd.Parameters.AddWithValue("subId", submissionId);
        return (int)(await cmd.ExecuteScalarAsync(cancellationToken))!;
    }

    private static async Task<int> InsertCandidateListAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid submissionId,
        int mediaVersion,
        int listVersion,
        NearbyIssues nearby,
        VisualScoreResponse? visualScores,
        CancellationToken cancellationToken)
    {
        var fingerprint = CandidateSnapshot.ComputeFingerprint(nearby.Issues);
        var scoreMap = ToScoreMap(visualScores);
        var ranked = CandidateRanking.Rank(nearby.Issues, scoreMap);

        await using (var insertList = new NpgsqlCommand("""
            INSERT INTO match_candidate_lists(id, submission_id, list_version, media_version, snapshot_fingerprint, search_radius_m, policy_version)
            VALUES (@id, @subId, @listVersion, @mv, @fingerprint, @radius, @policy)
            """, connection, transaction))
        {
            insertList.Parameters.AddWithValue("id", Guid.NewGuid());
            insertList.Parameters.AddWithValue("subId", submissionId);
            insertList.Parameters.AddWithValue("listVersion", listVersion);
            insertList.Parameters.AddWithValue("mv", mediaVersion);
            insertList.Parameters.AddWithValue("fingerprint", fingerprint);
            insertList.Parameters.AddWithValue("radius", NpgsqlDbType.Double, nearby.RadiusMeters);
            insertList.Parameters.AddWithValue("policy", nearby.PolicyVersion);
            await insertList.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var item in ranked)
        {
            await using var insertCand = new NpgsqlCommand("""
                INSERT INTO match_candidates(id, submission_id, list_version, road_issue_id, position, score, score_policy_version, road_issue_version, distance_m)
                VALUES (@id, @subId, @listVersion, @issueId, @pos, @score, @scorePolicy, @issueVersion, @dist)
                """, connection, transaction);
            insertCand.Parameters.AddWithValue("id", Guid.NewGuid());
            insertCand.Parameters.AddWithValue("subId", submissionId);
            insertCand.Parameters.AddWithValue("listVersion", listVersion);
            insertCand.Parameters.AddWithValue("issueId", item.Issue.RoadIssueId.Value);
            insertCand.Parameters.AddWithValue("pos", (short)item.Position);
            insertCand.Parameters.AddWithValue("score", item.VisualScore.HasValue ? item.VisualScore.Value : DBNull.Value);
            insertCand.Parameters.AddWithValue("scorePolicy", item.VisualScore.HasValue && visualScores?.PolicyVersion is not null ? visualScores.PolicyVersion : DBNull.Value);
            insertCand.Parameters.AddWithValue("issueVersion", item.Issue.Version);
            insertCand.Parameters.AddWithValue("dist", NpgsqlDbType.Double, item.Issue.DistanceMeters);
            await insertCand.ExecuteNonQueryAsync(cancellationToken);
        }

        return listVersion;
    }

    private static async Task<bool> EnqueueRescoreJobAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid submissionId,
        int mediaVersion,
        int targetListVersion,
        CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO jobs(id, submission_id, media_version, job_kind, target_list_version, idempotency_key, status, attempt)
            VALUES (@id, @subId, @mv, 'rescore', @listVersion, @key, 'Queued', 0)
            ON CONFLICT DO NOTHING
            RETURNING id
            """, connection, transaction);
        cmd.Parameters.AddWithValue("id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("subId", submissionId);
        cmd.Parameters.AddWithValue("mv", mediaVersion);
        cmd.Parameters.AddWithValue("listVersion", targetListVersion);
        cmd.Parameters.AddWithValue("key", $"rescore:{submissionId:N}:v{mediaVersion}:l{targetListVersion}");
        return await cmd.ExecuteScalarAsync(cancellationToken) is Guid;
    }

    private static async Task<Guid> InsertSubmissionObservationIdempotentAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid roadIssueId,
        Guid userId,
        Guid submissionId,
        string idempotencyKey,
        string observationKind,
        double? latitude,
        double? longitude,
        DateTimeOffset measuredAt,
        double accuracyMeters,
        CancellationToken cancellationToken)
    {
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO observations(id, road_issue_id, user_id, submission_id, observation_kind, idempotency_key, location, measured_at, accuracy_m)
            SELECT @id, ri.id, @userId, @subId, @kind, @key,
                   CASE WHEN @hasLoc THEN ST_SetSRID(ST_MakePoint(@lon, @lat), 4326)::geography ELSE ri.location END,
                   @measuredAt, @accuracy
            FROM road_issues ri
            WHERE ri.id = @issueId
            ON CONFLICT DO NOTHING
            RETURNING id
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("id", Guid.NewGuid());
            insert.Parameters.AddWithValue("issueId", roadIssueId);
            insert.Parameters.AddWithValue("userId", userId);
            insert.Parameters.AddWithValue("subId", submissionId);
            insert.Parameters.AddWithValue("kind", observationKind);
            insert.Parameters.AddWithValue("key", idempotencyKey);
            insert.Parameters.AddWithValue("hasLoc", latitude.HasValue && longitude.HasValue);
            insert.Parameters.AddWithValue("lon", NpgsqlDbType.Double, longitude ?? 0.0);
            insert.Parameters.AddWithValue("lat", NpgsqlDbType.Double, latitude ?? 0.0);
            insert.Parameters.AddWithValue("measuredAt", measuredAt);
            insert.Parameters.AddWithValue("accuracy", NpgsqlDbType.Double, Math.Max(0.0, accuracyMeters));
            if (await insert.ExecuteScalarAsync(cancellationToken) is Guid inserted)
            {
                await RecordSourceAsync(connection, transaction, inserted, submissionId, cancellationToken);
                return inserted;
            }
        }

        await using var lookup = new NpgsqlCommand("""
            SELECT id FROM observations WHERE road_issue_id = @issueId AND user_id = @userId LIMIT 1
            """, connection, transaction);
        lookup.Parameters.AddWithValue("issueId", roadIssueId);
        lookup.Parameters.AddWithValue("userId", userId);
        var existing = (Guid)(await lookup.ExecuteScalarAsync(cancellationToken))!;
        await RecordSourceAsync(connection, transaction, existing, submissionId, cancellationToken);
        return existing;
    }

    private static string ApprovalHash(AdminApproveSubmission approval) =>
        RequestHash(new { approval.SubmissionId, approval.MediaVersion, approval.Reason });

    private static async Task InsertReviewActionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        AdminApproveSubmission approval,
        CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO review_actions(id, admin_user_id, submission_id, idempotency_key, action, reason, request_hash)
            VALUES (@id, @adminId, @subId, @key, 'approve', @reason, @hash)
            """, connection, transaction);
        cmd.Parameters.AddWithValue("id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("adminId", approval.AdminUserId);
        cmd.Parameters.AddWithValue("subId", approval.SubmissionId);
        cmd.Parameters.AddWithValue("key", approval.IdempotencyKey);
        cmd.Parameters.AddWithValue("reason", (object?)approval.Reason ?? DBNull.Value);
        cmd.Parameters.AddWithValue("hash", ApprovalHash(approval));
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<string> ReadListFingerprintAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid submissionId,
        int listVersion,
        CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT snapshot_fingerprint
            FROM match_candidate_lists
            WHERE submission_id = @subId AND list_version = @listVersion
            """, connection, transaction);
        cmd.Parameters.AddWithValue("subId", submissionId);
        cmd.Parameters.AddWithValue("listVersion", listVersion);
        return await cmd.ExecuteScalarAsync(cancellationToken) as string ?? string.Empty;
    }

    private static async Task<List<(int Position, Guid RoadIssueId, double? VisualScore)>> ReadRawCandidateRowsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid submissionId,
        int listVersion,
        CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT position, road_issue_id, score
            FROM match_candidates
            WHERE submission_id = @subId AND list_version = @listVersion
            ORDER BY position ASC
            """, connection, transaction);
        cmd.Parameters.AddWithValue("subId", submissionId);
        cmd.Parameters.AddWithValue("listVersion", listVersion);
        var list = new List<(int, Guid, double?)>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add((reader.GetInt16(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetDouble(2)));
        }
        return list;
    }

    private static async Task<IReadOnlyList<MatchCandidateView>> LoadCandidateViewsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        Guid submissionId,
        int listVersion,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT mc.position, mc.road_issue_id, mc.road_issue_version, r.id,
                   ST_Y(ri.location::geometry), ST_X(ri.location::geometry),
                   mc.distance_m, mc.score, mc.score_policy_version, ma.id,
                   (SELECT count(*)::int FROM observations o WHERE o.road_issue_id = ri.id) AS observer_count
            FROM match_candidates mc
            JOIN road_issues ri ON ri.id = mc.road_issue_id
            LEFT JOIN reports r ON r.road_issue_id = ri.id AND r.is_current AND r.visibility = 'public'
            LEFT JOIN media_assets ma ON ma.id = r.safe_media_asset_id AND ma.kind = 'public-crop' AND ma.visibility = 'public-approved'
            WHERE mc.submission_id = @subId AND mc.list_version = @listVersion
            ORDER BY mc.position ASC
            """;
        await using var cmd = new NpgsqlCommand(sql, connection, transaction);
        cmd.Parameters.AddWithValue("subId", submissionId);
        cmd.Parameters.AddWithValue("listVersion", listVersion);
        var list = new List<MatchCandidateView>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new MatchCandidateView(
                reader.GetInt16(0),
                reader.GetGuid(1),
                reader.GetInt64(2),
                reader.IsDBNull(3) ? null : reader.GetGuid(3),
                reader.GetDouble(4),
                reader.GetDouble(5),
                reader.IsDBNull(6) ? null : reader.GetDouble(6),
                reader.IsDBNull(7) ? null : reader.GetDouble(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetGuid(9),
                reader.GetInt32(10)));
        }

        return list;
    }

    private static async Task<Dictionary<Guid, PublicIssueDetail>> LoadPublicIssueDetailsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        Guid[] issueIds,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT ri.id, r.id, ri.status,
                   ST_Y(ri.location::geometry), ST_X(ri.location::geometry),
                   ma.id,
                   (SELECT count(*)::int FROM observations o WHERE o.road_issue_id = ri.id) AS observer_count
            FROM road_issues ri
            JOIN reports r ON r.road_issue_id = ri.id AND r.is_current AND r.visibility = 'public'
            LEFT JOIN media_assets ma ON ma.id = r.safe_media_asset_id AND ma.kind = 'public-crop' AND ma.visibility = 'public-approved'
            WHERE ri.id = ANY(@ids)
            """;
        await using var cmd = new NpgsqlCommand(sql, connection, transaction);
        cmd.Parameters.AddWithValue("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid, issueIds);
        var dict = new Dictionary<Guid, PublicIssueDetail>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            dict[reader.GetGuid(0)] = new PublicIssueDetail(
                reader.GetGuid(1),
                reader.GetString(2),
                reader.GetDouble(3),
                reader.GetDouble(4),
                reader.IsDBNull(5) ? null : reader.GetGuid(5),
                reader.GetInt32(6));
        }

        return dict;
    }

    private static async Task<LockedSubmissionRow?> LoadSubmissionForUpdateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid submissionId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT id, owner_user_id, processing_status, publication_status, match_status,
                   current_media_version, candidate_list_version, linked_road_issue_id,
                   CASE WHEN location IS NOT NULL THEN ST_Y(location::geometry) ELSE NULL END,
                   CASE WHEN location IS NOT NULL THEN ST_X(location::geometry) ELSE NULL END,
                   location_accuracy_m, captured_at, measured_at, location_source, created_at
            FROM submissions
            WHERE id = @id
            FOR UPDATE
            """;
        await using var cmd = new NpgsqlCommand(sql, connection, transaction);
        cmd.Parameters.AddWithValue("id", submissionId);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new LockedSubmissionRow(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetInt32(5),
            reader.GetInt32(6),
            reader.IsDBNull(7) ? null : reader.GetGuid(7),
            reader.IsDBNull(8) ? null : reader.GetDouble(8),
            reader.IsDBNull(9) ? null : reader.GetDouble(9),
            reader.IsDBNull(10) ? null : reader.GetDouble(10),
            reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11),
            reader.IsDBNull(12) ? null : reader.GetFieldValue<DateTimeOffset>(12),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            reader.GetFieldValue<DateTimeOffset>(14));
    }

    private static LocationMeasurement BuildSubmissionMeasurement(
        double latitude,
        double longitude,
        double? accuracyMeters,
        DateTimeOffset? measuredAt,
        string? locationSource) =>
        new(latitude, longitude, accuracyMeters, measuredAt, ParseLocationSourceOrDefault(locationSource, LocationSource.Pin));

    private static IReadOnlyDictionary<RoadIssueId, double> ToScoreMap(VisualScoreResponse? visualScores)
    {
        if (visualScores is null || visualScores.Scores.Count == 0)
            return new Dictionary<RoadIssueId, double>();
        return visualScores.Scores.ToDictionary(kv => new RoadIssueId(kv.Key), kv => kv.Value);
    }

    private static IReadOnlyList<OrientedDetection> SelectFallbackDetections(
        IReadOnlyList<InferenceDetection> rawDetections,
        int width,
        int height)
    {
        if (rawDetections.Count == 0) return [];
        if (width > 0 && height > 0)
        {
            var inputs = rawDetections.Select(d => new DetectionBoxInput(d.DetectionIndex, d.Confidence, d.X, d.Y, d.Width, d.Height));
            var selection = PrimaryDetectionSelector.Select(inputs, width, height, ExifOrientation.TopLeft, coordinatesAlreadyOriented: true);
            if (selection.Detections.Count > 0) return selection.Detections;
        }

        return rawDetections
            .Select(d => new OrientedDetection(d.DetectionIndex, d.Confidence, d.X, d.Y, d.Width, d.Height, 0, d.IsPrimary))
            .ToList();
    }

    private static bool NullableDoubleEquals(double? a, double? b)
    {
        if (!a.HasValue && !b.HasValue) return true;
        if (!a.HasValue || !b.HasValue) return false;
        return Math.Abs(a.Value - b.Value) <= 1e-9;
    }

    private sealed record PublicIssueDetail(
        Guid ReportId,
        string Status,
        double Latitude,
        double Longitude,
        Guid? ApprovedCropAssetId,
        int ObserverCount);

    private sealed record LockedSubmissionRow(
        Guid Id,
        Guid OwnerUserId,
        string ProcessingStatus,
        string PublicationStatus,
        string MatchStatus,
        int CurrentMediaVersion,
        int CandidateListVersion,
        Guid? LinkedRoadIssueId,
        double? Latitude,
        double? Longitude,
        double? AccuracyMeters,
        DateTimeOffset? CapturedAt,
        DateTimeOffset? MeasuredAt,
        string? LocationSource,
        DateTimeOffset CreatedAt);
}
