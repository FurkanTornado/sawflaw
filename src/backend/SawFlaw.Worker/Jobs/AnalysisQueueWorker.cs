using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SawFlaw.Application;
using SawFlaw.Domain.Matching;
using SawFlaw.Infrastructure;
using SawFlaw.Infrastructure.Inference;

namespace SawFlaw.Worker.Jobs;

/// <summary>
/// Configurable runtime parameters for the single analysis worker.
/// Defaults are local/dev technical guardrails only; they are NOT approved MVP SLAs or retry policies.
/// </summary>
public sealed record WorkerRuntimeOptions(
    string WorkerId,
    string ContractVersion,
    TimeSpan PollInterval,
    TimeSpan LeaseDuration,
    TimeSpan RequestTimeout,
    int MaxAttempts,
    TimeSpan RetryBaseDelay,
    TimeSpan OrphanGracePeriod,
    TimeSpan ReconcileInterval);

public sealed class AnalysisQueueWorker(
    ISawFlawStore store,
    IPrivateMediaStorage mediaStorage,
    IInferenceClient inferenceClient,
    IImageCropProcessor cropProcessor,
    IVisualSimilarityScorer visualScorer,
    WorkerRuntimeOptions options,
    ILogger<AnalysisQueueWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation(
            "WORKER_STARTED workerId={WorkerId} leaseSec={LeaseSec} timeoutSec={TimeoutSec} maxAttempts={MaxAttempts} retryBaseMs={RetryBaseMs}",
            options.WorkerId,
            options.LeaseDuration.TotalSeconds,
            options.RequestTimeout.TotalSeconds,
            options.MaxAttempts,
            options.RetryBaseDelay.TotalMilliseconds);

        await RunReconciliationSafeAsync(stoppingToken);
        var lastReconcile = DateTimeOffset.UtcNow;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (DateTimeOffset.UtcNow - lastReconcile >= options.ReconcileInterval)
                {
                    await RunReconciliationSafeAsync(stoppingToken);
                    lastReconcile = DateTimeOffset.UtcNow;
                }

                var claimResult = await store.ClaimNextJobAsync(
                    options.WorkerId,
                    options.LeaseDuration,
                    options.MaxAttempts,
                    stoppingToken);

                if (claimResult.ReclaimedLease is { } reclaimed)
                {
                    logger.LogWarning(
                        "LEASE_RECLAIMED jobId={JobId} submissionId={SubmissionId} attempt={Attempt} action={Action}",
                        reclaimed.JobId,
                        reclaimed.SubmissionId,
                        reclaimed.Attempt,
                        reclaimed.ActionTaken);
                }

                if (claimResult.Job is null)
                {
                    await Task.Delay(options.PollInterval, stoppingToken);
                    continue;
                }

                if (string.Equals(claimResult.Job.JobKind, "rescore", StringComparison.Ordinal))
                {
                    await ProcessRescoreJobAsync(claimResult.Job, stoppingToken);
                }
                else
                {
                    await ProcessAnalyzeJobAsync(claimResult.Job, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "WORKER_LOOP_ERROR workerId={WorkerId}", options.WorkerId);
                try
                {
                    await Task.Delay(options.PollInterval, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        logger.LogInformation("WORKER_STOPPED workerId={WorkerId}", options.WorkerId);
    }

    private async Task ProcessRescoreJobAsync(ClaimedAnalysisJob job, CancellationToken stoppingToken)
    {
        logger.LogInformation(
            "RESCORE_JOB_CLAIMED jobId={JobId} submissionId={SubmissionId} mediaVersion={MediaVersion} attempt={Attempt}",
            job.JobId,
            job.SubmissionId,
            job.MediaVersion,
            job.Attempt);

        using var leaseCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var renewalTask = RenewLeaseLoopAsync(job.JobId, leaseCts.Token);

        try
        {
            VisualScoreResponse? visualScores = null;
            if (job.Latitude.HasValue && job.Longitude.HasValue && !string.IsNullOrWhiteSpace(job.CropStorageKey))
            {
                var measurement = new LocationMeasurement(
                    job.Latitude.Value,
                    job.Longitude.Value,
                    job.AccuracyMeters,
                    job.MeasuredAt,
                    PostgresSawFlawStore.ParseLocationSourceOrDefault(job.LocationSource, LocationSource.Pin));

                var candidates = await store.FindVisualScoreCandidatesAsync(measurement, stoppingToken);
                if (candidates.Count > 0)
                {
                    visualScores = await ScoreCandidatesSafeAsync(
                        new VisualScoreRequest(job.SubmissionId, job.MediaVersion, job.CropStorageKey, candidates),
                        stoppingToken);
                }
            }

            var persisted = await store.CompleteRescoreJobAsync(job, visualScores, stoppingToken);
            logger.LogInformation(
                "RESCORE_JOB_COMPLETED jobId={JobId} submissionId={SubmissionId} persisted={Persisted} scoredCount={ScoredCount}",
                job.JobId,
                job.SubmissionId,
                persisted,
                visualScores?.Scores.Count ?? 0);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "RESCORE_JOB_FAILED jobId={JobId} submissionId={SubmissionId}", job.JobId, job.SubmissionId);
            await HandleFailureAsync(job, "rescore_error", ex.Message, stoppingToken);
        }
        finally
        {
            leaseCts.Cancel();
            await AwaitQuietlyAsync(renewalTask);
        }
    }

    private async Task ProcessAnalyzeJobAsync(ClaimedAnalysisJob job, CancellationToken stoppingToken)
    {
        logger.LogInformation(
            "JOB_CLAIMED jobId={JobId} submissionId={SubmissionId} mediaVersion={MediaVersion} attempt={Attempt} maxAttempts={MaxAttempts} leaseOwner={LeaseOwner}",
            job.JobId,
            job.SubmissionId,
            job.MediaVersion,
            job.Attempt,
            job.ConfiguredMaxAttempts,
            job.LeaseOwner);

        // Verify durable private media exists and matches its recorded SHA-256 before calling inference.
        bool mediaValid;
        try
        {
            mediaValid = await mediaStorage.ExistsVerifiedAsync(job.StorageKey, job.Sha256, stoppingToken);
        }
        catch (InvalidDataException ex)
        {
            logger.LogError(ex, "MEDIA_INTEGRITY_ERROR jobId={JobId} submissionId={SubmissionId}", job.JobId, job.SubmissionId);
            await HandleFailureAsync(job, "media_integrity_mismatch", ex.Message, stoppingToken);
            return;
        }

        if (!mediaValid)
        {
            await HandleFailureAsync(job, "media_missing", $"Private media file missing for storage key '{job.StorageKey}'.", stoppingToken);
            return;
        }

        var request = new InferenceRequest(
            options.ContractVersion,
            job.JobId,
            job.SubmissionId,
            job.MediaAssetId,
            job.MediaVersion,
            job.Attempt,
            checked((int)options.RequestTimeout.TotalMilliseconds),
            job.StorageKey,
            job.ContentType,
            job.Sha256,
            job.ByteLength,
            job.Width,
            job.Height);

        using var leaseCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var renewalTask = RenewLeaseLoopAsync(job.JobId, leaseCts.Token);

        var stopwatch = Stopwatch.StartNew();
        logger.LogInformation(
            "AI_CALL_START jobId={JobId} submissionId={SubmissionId} attempt={Attempt}",
            job.JobId,
            job.SubmissionId,
            job.Attempt);

        InferenceResponse? response = null;
        string? failureCode = null;
        string? failureMessage = null;

        try
        {
            response = await AnalyzeWithDeadlineAsync(request, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Worker is shutting down cleanly; leave lease to expire/reclaim if unfinished.
            leaseCts.Cancel();
            await AwaitQuietlyAsync(renewalTask);
            throw;
        }
        catch (OperationCanceledException)
        {
            failureCode = "ai_timeout";
            failureMessage = $"Internal AI call exceeded configured request timeout ({options.RequestTimeout.TotalSeconds:0.###}s).";
        }
        catch (InferenceTransientException ex)
        {
            failureCode = ex.ErrorCode;
            failureMessage = ex.Message;
        }
        catch (Exception ex)
        {
            failureCode = "worker_unexpected_error";
            failureMessage = ex.Message;
        }
        finally
        {
            stopwatch.Stop();
        }

        if (response is null)
        {
            leaseCts.Cancel();
            await AwaitQuietlyAsync(renewalTask);

            logger.LogWarning(
                "AI_CALL_FAILED jobId={JobId} submissionId={SubmissionId} attempt={Attempt} elapsedMs={ElapsedMs} errorCode={ErrorCode}",
                job.JobId,
                job.SubmissionId,
                job.Attempt,
                stopwatch.ElapsedMilliseconds,
                failureCode);

            await HandleFailureAsync(job, failureCode ?? "ai_error", failureMessage ?? "Inference failed.", stoppingToken);
            return;
        }

        logger.LogInformation(
            "AI_CALL_END jobId={JobId} submissionId={SubmissionId} attempt={Attempt} elapsedMs={ElapsedMs} outcome={Outcome} isMock={IsMock} modelVersion={ModelVersion}",
            job.JobId,
            job.SubmissionId,
            job.Attempt,
            stopwatch.ElapsedMilliseconds,
            response.Outcome,
            response.IsMock,
            response.ModelVersion);

        IReadOnlyList<OrientedDetection>? orientedDetections = null;
        PreparedCropAsset? preparedCrop = null;
        VisualScoreResponse? visualScores = null;

        try
        {
            // Step 1 (outside DB locks): select primary detection (ADR-007) and generate EXIF-free crop (AC-06/AC-07).
            if (response.Detections.Count > 0)
            {
                (orientedDetections, preparedCrop) = await PreparePrimaryCropAsync(job, response, stoppingToken);
            }

            // Step 2 (outside DB locks): compute visual similarity scores for nearby active candidates (K04 / ADR-006).
            if (response.Outcome == InferenceOutcomeKind.Detected
                && preparedCrop is not null
                && job.Latitude.HasValue && job.Longitude.HasValue)
            {
                var measurement = new LocationMeasurement(
                    job.Latitude.Value,
                    job.Longitude.Value,
                    job.AccuracyMeters,
                    job.MeasuredAt,
                    PostgresSawFlawStore.ParseLocationSourceOrDefault(job.LocationSource, LocationSource.Pin));

                var candidates = await store.FindVisualScoreCandidatesAsync(measurement, stoppingToken);
                if (candidates.Count > 0)
                {
                    visualScores = await ScoreCandidatesSafeAsync(
                        new VisualScoreRequest(job.SubmissionId, job.MediaVersion, preparedCrop.StorageKey, candidates),
                        stoppingToken);
                }
            }
        }
        finally
        {
            leaseCts.Cancel();
            await AwaitQuietlyAsync(renewalTask);
        }

        var persisted = await store.CompleteJobSuccessAsync(
            job,
            response,
            orientedDetections,
            preparedCrop,
            visualScores,
            stoppingToken);

        if (persisted)
        {
            logger.LogInformation(
                "JOB_COMPLETED jobId={JobId} submissionId={SubmissionId} attempt={Attempt} outcome={Outcome} cropCreated={CropCreated} workerReleased=true",
                job.JobId,
                job.SubmissionId,
                job.Attempt,
                response.Outcome,
                preparedCrop is not null);
        }
        else
        {
            if (preparedCrop is not null)
            {
                await mediaStorage.TryDeleteUncommittedAsync(preparedCrop.StorageKey, CancellationToken.None);
            }

            logger.LogWarning(
                "JOB_FENCING_SKIPPED jobId={JobId} submissionId={SubmissionId} attempt={Attempt} leaseOwner={LeaseOwner}",
                job.JobId,
                job.SubmissionId,
                job.Attempt,
                job.LeaseOwner);
        }
    }

    private async Task<(IReadOnlyList<OrientedDetection>? Detections, PreparedCropAsset? Crop)> PreparePrimaryCropAsync(
        ClaimedAnalysisJob job,
        InferenceResponse response,
        CancellationToken stoppingToken)
    {
        await using var stream = await mediaStorage.OpenReadVerifiedAsync(job.StorageKey, job.Sha256, stoppingToken);
        if (stream is null)
            return (null, null);

        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, stoppingToken);
        var originalBytes = ms.ToArray();

        var cropOutcome = cropProcessor.SelectPrimaryAndCrop(
            originalBytes,
            response.Detections,
            response.CoordinatesOriented);

        if (!cropOutcome.Succeeded || cropOutcome.Crop is null)
        {
            logger.LogWarning(
                "CROP_GENERATION_SKIPPED jobId={JobId} submissionId={SubmissionId} errorCode={ErrorCode} error={Error}",
                job.JobId,
                job.SubmissionId,
                cropOutcome.ErrorCode,
                cropOutcome.ErrorMessage);
            return (cropOutcome.Selection?.Detections, null);
        }

        var cropAssetId = Guid.NewGuid();
        var cropStorageKey = await mediaStorage.StageAndCommitAsync(
            job.SubmissionId,
            job.MediaVersion,
            cropAssetId,
            cropOutcome.Crop.FileExtension,
            cropOutcome.Crop.Bytes,
            stoppingToken);

        var prepared = new PreparedCropAsset(
            cropAssetId,
            cropStorageKey,
            cropOutcome.Crop.ContentType,
            cropOutcome.Crop.Sha256,
            cropOutcome.Crop.Bytes.LongLength,
            cropOutcome.Crop.Width,
            cropOutcome.Crop.Height);

        return (cropOutcome.Selection?.Detections, prepared);
    }

    private async Task<VisualScoreResponse?> ScoreCandidatesSafeAsync(
        VisualScoreRequest request,
        CancellationToken stoppingToken)
    {
        try
        {
            return await visualScorer.ScoreAsync(request, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "VISUAL_SCORING_FALLBACK_TO_DISTANCE submissionId={SubmissionId}", request.SubmissionId);
            return null;
        }
    }

    private async Task<InferenceResponse> AnalyzeWithDeadlineAsync(
        InferenceRequest request,
        CancellationToken stoppingToken)
    {
        using var analysisCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var analysisTask = inferenceClient.AnalyzeAsync(request, analysisCts.Token);
        var timeoutTask = Task.Delay(options.RequestTimeout);
        var shutdownTask = Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
        var completedTask = await Task.WhenAny(analysisTask, timeoutTask, shutdownTask);

        if (analysisTask.IsCompleted || completedTask == analysisTask)
        {
            return await analysisTask;
        }

        var shuttingDown = stoppingToken.IsCancellationRequested || completedTask == shutdownTask;
        if (shuttingDown)
        {
            logger.LogWarning(
                "AI_CALL_SHUTDOWN_CANCEL_STARTED jobId={JobId} submissionId={SubmissionId} attempt={Attempt}",
                request.JobId,
                request.SubmissionId,
                request.Attempt);
        }
        else
        {
            logger.LogWarning(
                "AI_CALL_TIMEOUT_CANCEL_STARTED jobId={JobId} submissionId={SubmissionId} attempt={Attempt} timeoutMs={TimeoutMs}",
                request.JobId,
                request.SubmissionId,
                request.Attempt,
                (int)options.RequestTimeout.TotalMilliseconds);
        }

        var terminationConfirmed = false;
        var cancellationState = "unconfirmed";
        using (var cancelTimeoutCts = new CancellationTokenSource(options.RequestTimeout))
        {
            try
            {
                var cancellation = await inferenceClient.CancelAsync(request.JobId, request.Attempt, cancelTimeoutCts.Token);
                terminationConfirmed = cancellation.TerminationConfirmed;
                cancellationState = cancellation.State;
            }
            catch (Exception ex)
            {
                cancellationState = ex is OperationCanceledException ? "ack_timeout" : "ack_unavailable";
                logger.LogWarning(ex,
                    "AI_CALL_CANCEL_ACK_ERROR jobId={JobId} submissionId={SubmissionId} attempt={Attempt} state={State}",
                    request.JobId,
                    request.SubmissionId,
                    request.Attempt,
                    cancellationState);
            }
        }

        analysisCts.Cancel();
        _ = analysisTask.ContinueWith(
            static task => _ = task.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        logger.LogWarning(
            "AI_CALL_CANCEL_RESULT jobId={JobId} submissionId={SubmissionId} attempt={Attempt} terminationConfirmed={TerminationConfirmed} state={State}",
            request.JobId,
            request.SubmissionId,
            request.Attempt,
            terminationConfirmed,
            cancellationState);

        if (shuttingDown)
        {
            throw new OperationCanceledException("Worker shutdown requested while analysis was active.", stoppingToken);
        }

        throw new InferenceTransientException(
            "ai_timeout",
            terminationConfirmed
                ? $"Internal AI execution exceeded its configured limit ({options.RequestTimeout.TotalSeconds:0.###}s) and termination was confirmed."
                : $"Internal AI execution exceeded its configured limit ({options.RequestTimeout.TotalSeconds:0.###}s); remote termination was not confirmed and the service-side slot remains authoritative.");
    }

    private async Task HandleFailureAsync(ClaimedAnalysisJob job, string errorCode, string errorMessage, CancellationToken stoppingToken)
    {
        var multiplier = Math.Pow(2, Math.Clamp(job.Attempt - 1, 0, 6));
        var retryDelay = TimeSpan.FromMilliseconds(options.RetryBaseDelay.TotalMilliseconds * multiplier);
        var persisted = await store.CompleteJobFailureAsync(job, errorCode, errorMessage, retryDelay, stoppingToken);
        if (!persisted)
        {
            logger.LogWarning(
                "JOB_FAILURE_FENCING_SKIPPED jobId={JobId} submissionId={SubmissionId} attempt={Attempt}",
                job.JobId,
                job.SubmissionId,
                job.Attempt);
            return;
        }

        if (job.Attempt < job.ConfiguredMaxAttempts)
        {
            logger.LogWarning(
                "JOB_RETRY_SCHEDULED jobId={JobId} submissionId={SubmissionId} attempt={Attempt} maxAttempts={MaxAttempts} errorCode={ErrorCode} retryDelayMs={RetryDelayMs}",
                job.JobId,
                job.SubmissionId,
                job.Attempt,
                job.ConfiguredMaxAttempts,
                errorCode,
                (int)retryDelay.TotalMilliseconds);
        }
        else
        {
            logger.LogWarning(
                "JOB_FAILED_REVIEW jobId={JobId} submissionId={SubmissionId} attempt={Attempt} maxAttempts={MaxAttempts} errorCode={ErrorCode}",
                job.JobId,
                job.SubmissionId,
                job.Attempt,
                job.ConfiguredMaxAttempts,
                errorCode);
        }
    }

    private async Task RenewLeaseLoopAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var renewEvery = TimeSpan.FromMilliseconds(Math.Max(250, options.LeaseDuration.TotalMilliseconds / 3.0));
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(renewEvery, cancellationToken);
                await store.RenewJobLeaseAsync(jobId, options.WorkerId, options.LeaseDuration, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "LEASE_RENEW_ERROR jobId={JobId}", jobId);
            }
        }
    }

    private async Task RunReconciliationSafeAsync(CancellationToken stoppingToken)
    {
        try
        {
            var committedKeys = await store.ListCommittedStorageKeysAsync(stoppingToken);
            var report = await mediaStorage.ReconcileAsync(committedKeys, options.OrphanGracePeriod, stoppingToken);
            logger.LogInformation(
                "RECONCILE_SUMMARY stagingOrphansRemoved={StagingRemoved} privateOrphansRemoved={PrivateRemoved} missingCommittedAssets={MissingAssets}",
                report.StagingOrphansRemoved,
                report.PrivateOrphansRemoved,
                report.MissingCommittedAssets);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "RECONCILE_ERROR workerId={WorkerId}", options.WorkerId);
        }
    }

    private static async Task AwaitQuietlyAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
        }
    }
}
