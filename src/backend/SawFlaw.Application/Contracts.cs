using SawFlaw.Domain;
using SawFlaw.Domain.Matching;

namespace SawFlaw.Application;

public sealed record AuthenticatedUser(Guid Id, string Email, IReadOnlyList<string> Roles);
public sealed record UserCredential(Guid Id, string Email, string PasswordHash, IReadOnlyList<string> Roles, bool IsActive);
public sealed record PublicReport(
    Guid Id,
    Guid RoadIssueId,
    double Latitude,
    double Longitude,
    DateTimeOffset PublishedAt,
    Guid? SafeMediaAssetId = null,
    int ConfirmingUsers = 0,
    int Density = 1);
public sealed record OwnedSubmission(
    Guid Id,
    Guid OwnerUserId,
    string ProcessingStatus,
    string PublicationStatus,
    string MatchStatus,
    int CurrentMediaVersion,
    DateTimeOffset CreatedAt,
    int CandidateListVersion = 0,
    Guid? LinkedRoadIssueId = null,
    string? LocationSource = null);
public sealed record NewUser(string Email, string PasswordHash);
public sealed record NewObservation(
    Guid RoadIssueId,
    Guid UserId,
    string IdempotencyKey,
    double Latitude,
    double Longitude,
    DateTimeOffset MeasuredAt,
    double AccuracyMeters,
    LocationSource LocationSource = LocationSource.Gps);
public sealed record ObservationWrite(Guid Id, bool WasCreated);

public enum RegistrationResult { Created, EmailAlreadyExists }
public enum ObservationWriteResultKind { Created, Existing, Conflict, RoadIssueNotFound, ProximityRejected }
public sealed record ObservationWriteResult(
    ObservationWriteResultKind Kind,
    Guid? ObservationId = null,
    ProximityResult? ProximityFailure = null,
    double? DistanceMeters = null,
    string? PolicyVersion = null);

// G04 upload, media validation, private volume, queue, and decoupled mock AI contracts.
// Numeric defaults here are local/dev runtime guardrails only; they are NOT approved MVP SLAs or product policies.
public sealed record MediaValidationOptions(
    long MaxUploadBytes,
    int MinWidth,
    int MinHeight,
    int MaxWidth,
    int MaxHeight,
    long MaxPixels);

public sealed record ValidatedImageMetadata(
    string ContentType,
    string FileExtension,
    int Width,
    int Height,
    long ByteLength,
    string Sha256);

public sealed record MediaValidationOutcome(
    bool IsValid,
    ValidatedImageMetadata? Metadata = null,
    string? ErrorCode = null,
    string? ErrorMessage = null);

public sealed record NewSubmissionUpload(
    Guid SubmissionId,
    Guid MediaAssetId,
    Guid OwnerUserId,
    string IdempotencyKey,
    string RequestHash,
    string? CaptureSource,
    double? Latitude,
    double? Longitude,
    double? AccuracyMeters,
    DateTimeOffset? CapturedAt,
    DateTimeOffset? MeasuredAt,
    string StorageKey,
    ValidatedImageMetadata Media,
    int? ConfiguredMaxAttempts,
    string? LocationSource = null);

public enum SubmissionUploadResultKind { Created, Existing, Conflict }

public sealed record SubmissionUploadResult(
    SubmissionUploadResultKind Kind,
    Guid? SubmissionId = null,
    Guid? MediaAssetId = null,
    Guid? JobId = null,
    int MediaVersion = 0,
    string? ProcessingStatus = null,
    string? PublicationStatus = null,
    string? MatchStatus = null);

public sealed record ExistingSubmissionLookup(
    Guid SubmissionId,
    Guid? MediaAssetId,
    Guid? JobId,
    string? RequestHash,
    int MediaVersion,
    string ProcessingStatus,
    string PublicationStatus,
    string MatchStatus);

public sealed record PrivateMediaAssetRecord(
    Guid Id,
    Guid SubmissionId,
    Guid OwnerUserId,
    int Version,
    string Kind,
    string Visibility,
    string StorageKey,
    string ContentType,
    string Sha256,
    long ByteLength);

public sealed record ClaimedAnalysisJob(
    Guid JobId,
    Guid SubmissionId,
    Guid OwnerUserId,
    Guid MediaAssetId,
    int MediaVersion,
    int Attempt,
    int ConfiguredMaxAttempts,
    string LeaseOwner,
    DateTimeOffset LeaseExpiresAt,
    string StorageKey,
    string ContentType,
    string Sha256,
    long ByteLength,
    int Width,
    int Height,
    string JobKind = "analyze",
    double? Latitude = null,
    double? Longitude = null,
    double? AccuracyMeters = null,
    DateTimeOffset? MeasuredAt = null,
    string? LocationSource = null,
    string? CropStorageKey = null,
    string? CropSha256 = null);

public sealed record ReclaimedLeaseInfo(
    Guid JobId,
    Guid SubmissionId,
    int Attempt,
    string ActionTaken);

public sealed record JobClaimResult(
    ClaimedAnalysisJob? Job,
    ReclaimedLeaseInfo? ReclaimedLease = null);

public sealed record InferenceRequest(
    string ContractVersion,
    Guid JobId,
    Guid SubmissionId,
    Guid MediaAssetId,
    int MediaVersion,
    int Attempt,
    int ExecutionTimeoutMs,
    string StorageKey,
    string ContentType,
    string Sha256,
    long ByteLength,
    int Width,
    int Height);

public sealed record InferenceDetection(
    int DetectionIndex,
    double Confidence,
    double X,
    double Y,
    double Width,
    double Height,
    bool IsPrimary);

public enum InferenceOutcomeKind
{
    Detected,
    AwaitingUser,
    NoDetection,
    LowConfidence,
    InvalidQuality
}

public sealed record InferenceResponse(
    string ContractVersion,
    bool IsMock,
    string ModelVersion,
    string PolicyVersion,
    InferenceOutcomeKind Outcome,
    int DurationMs,
    IReadOnlyList<InferenceDetection> Detections,
    string? ErrorCode = null,
    bool CoordinatesOriented = false);

public sealed record InferenceCancellationResult(bool TerminationConfirmed, string State);

public sealed record MediaReconciliationReport(
    int StagingOrphansRemoved,
    int PrivateOrphansRemoved,
    int MissingCommittedAssets,
    IReadOnlyList<string> RemovedKeys,
    IReadOnlyList<string> MissingKeys);

// G08: primary detection crop, visual similarity scorer, matching, and admin approval contracts.
public sealed record GeneratedCropData(
    byte[] Bytes,
    string ContentType,
    string FileExtension,
    int Width,
    int Height,
    string Sha256);

public sealed record PrimaryCropOutcome(
    bool Succeeded,
    PrimaryDetectionSelection? Selection = null,
    GeneratedCropData? Crop = null,
    string? ErrorCode = null,
    string? ErrorMessage = null);

public sealed record PreparedCropAsset(
    Guid MediaAssetId,
    string StorageKey,
    string ContentType,
    string Sha256,
    long ByteLength,
    int Width,
    int Height);

public sealed record VisualScoreCandidate(
    Guid RoadIssueId,
    Guid? SafeMediaAssetId,
    string? StorageKey);

public sealed record VisualScoreRequest(
    Guid SubmissionId,
    int MediaVersion,
    string QueryCropStorageKey,
    IReadOnlyList<VisualScoreCandidate> Candidates);

public sealed record VisualScoreResponse(
    string? PolicyVersion,
    IReadOnlyDictionary<Guid, double> Scores);

public sealed record NearbyIssueSummary(
    Guid RoadIssueId,
    Guid ReportId,
    long Version,
    string Status,
    double Latitude,
    double Longitude,
    double DistanceMeters,
    Guid? SafeMediaAssetId,
    int ObserverCount,
    bool CanConfirmWithoutPhoto);

public sealed record NearbyIssuesResponse(
    string PolicyVersion,
    bool IsProvisional,
    double RadiusMeters,
    bool WasTruncated,
    IReadOnlyList<NearbyIssueSummary> Items);

public sealed record MatchCandidateView(
    int Position,
    Guid RoadIssueId,
    long RoadIssueVersion,
    Guid? ReportId,
    double Latitude,
    double Longitude,
    double? DistanceMeters,
    double? VisualScore,
    string? ScorePolicyVersion,
    Guid? SafeMediaAssetId,
    int ObserverCount);

public sealed record SubmissionMatchesView(
    Guid SubmissionId,
    string ProcessingStatus,
    string PublicationStatus,
    string MatchStatus,
    int CandidateListVersion,
    bool RequiresEmptyConfirmation,
    IReadOnlyList<MatchCandidateView> Candidates);

public sealed record SubmitMatchDecision(
    Guid SubmissionId,
    Guid UserId,
    string IdempotencyKey,
    int CandidateListVersion,
    string DecisionKind,
    Guid? SelectedRoadIssueId);

public enum MatchDecisionResultKind
{
    Applied,
    Replayed,
    StaleCandidateList,
    NotFound,
    Conflict,
    InvalidCandidate,
    NotAwaitingUser
}

public sealed record MatchDecisionResult(
    MatchDecisionResultKind Kind,
    Guid? SubmissionId = null,
    int CandidateListVersion = 0,
    string? DecisionKind = null,
    Guid? SelectedRoadIssueId = null,
    string? MatchStatus = null,
    string? PublicationStatus = null,
    Guid? ObservationId = null,
    bool RequiresEmptyConfirmation = false,
    bool RescoreQueued = false,
    IReadOnlyList<MatchCandidateView>? CurrentCandidates = null,
    string? ErrorCode = null,
    string? ErrorMessage = null);

public sealed record AdminApproveSubmission(
    Guid SubmissionId,
    Guid AdminUserId,
    string IdempotencyKey,
    string? Reason,
    int MediaVersion);

public enum AdminApprovalResultKind
{
    Approved,
    Replayed,
    CandidatesChanged,
    NotFound,
    ValidationFailed,
    Conflict
}

public sealed record AdminApprovalResult(
    AdminApprovalResultKind Kind,
    Guid? SubmissionId = null,
    Guid? RoadIssueId = null,
    Guid? ReportId = null,
    Guid? CropAssetId = null,
    string? PublicationStatus = null,
    string? MatchStatus = null,
    int CandidateListVersion = 0,
    bool RequiresEmptyConfirmation = false,
    bool RescoreQueued = false,
    IReadOnlyList<MatchCandidateView>? CurrentCandidates = null,
    string? ErrorCode = null,
    string? ErrorMessage = null);

public interface IMediaValidator
{
    MediaValidationOutcome Validate(string? declaredContentType, ReadOnlySpan<byte> payload, MediaValidationOptions options);
}

public interface IImageCropProcessor
{
    PrimaryCropOutcome SelectPrimaryAndCrop(
        ReadOnlySpan<byte> originalImageBytes,
        IReadOnlyList<InferenceDetection> detections,
        bool coordinatesAlreadyOriented = false);
}

public interface IVisualSimilarityScorer
{
    Task<VisualScoreResponse> ScoreAsync(VisualScoreRequest request, CancellationToken cancellationToken);
}

public interface IPrivateMediaStorage
{
    Task<string> StageAndCommitAsync(Guid submissionId, int version, Guid mediaAssetId, string extension, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken);
    Task TryDeleteUncommittedAsync(string storageKey, CancellationToken cancellationToken);
    Task<Stream?> OpenReadVerifiedAsync(string storageKey, string expectedSha256, CancellationToken cancellationToken);
    Task<bool> ExistsVerifiedAsync(string storageKey, string expectedSha256, CancellationToken cancellationToken);
    Task<MediaReconciliationReport> ReconcileAsync(IReadOnlySet<string> committedStorageKeys, TimeSpan orphanGracePeriod, CancellationToken cancellationToken);
}

public interface IInferenceClient
{
    Task<InferenceResponse> AnalyzeAsync(InferenceRequest request, CancellationToken cancellationToken);
    Task<InferenceCancellationResult> CancelAsync(Guid jobId, int attempt, CancellationToken cancellationToken);
}

public interface ISawFlawStore
{
    Task<RegistrationResult> RegisterAsync(NewUser user, CancellationToken cancellationToken);
    Task<UserCredential?> FindCredentialAsync(string normalizedEmail, CancellationToken cancellationToken);
    Task<IReadOnlyList<PublicReport>> GetPublicReportsAsync(CancellationToken cancellationToken);
    Task<PublicReport?> GetPublicReportAsync(Guid reportId, CancellationToken cancellationToken);
    Task<OwnedSubmission?> GetSubmissionAsync(Guid submissionId, CancellationToken cancellationToken);
    Task<IReadOnlyList<OwnedSubmission>> GetSubmissionsForOwnerAsync(Guid ownerUserId, CancellationToken cancellationToken);
    Task<ExistingSubmissionLookup?> FindSubmissionByIdempotencyKeyAsync(Guid ownerUserId, string idempotencyKey, CancellationToken cancellationToken);
    Task<SubmissionUploadResult> CreateSubmissionAsync(NewSubmissionUpload upload, CancellationToken cancellationToken);
    Task<PrivateMediaAssetRecord?> GetPrivateMediaAssetAsync(Guid submissionId, int version, string kind, CancellationToken cancellationToken);
    Task<PrivateMediaAssetRecord?> GetApprovedPublicCropAssetAsync(Guid mediaAssetId, CancellationToken cancellationToken);
    Task<IReadOnlySet<string>> ListCommittedStorageKeysAsync(CancellationToken cancellationToken);
    Task<JobClaimResult> ClaimNextJobAsync(string workerId, TimeSpan leaseDuration, int defaultMaxAttempts, CancellationToken cancellationToken);
    Task<bool> RenewJobLeaseAsync(Guid jobId, string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken);
    Task<IReadOnlyList<VisualScoreCandidate>> FindVisualScoreCandidatesAsync(LocationMeasurement measurement, CancellationToken cancellationToken);
    Task<bool> CompleteJobSuccessAsync(
        ClaimedAnalysisJob job,
        InferenceResponse response,
        IReadOnlyList<OrientedDetection>? orientedDetections,
        PreparedCropAsset? preparedCrop,
        VisualScoreResponse? visualScores,
        CancellationToken cancellationToken);
    Task<bool> CompleteRescoreJobAsync(
        ClaimedAnalysisJob job,
        VisualScoreResponse? visualScores,
        CancellationToken cancellationToken);
    Task<bool> CompleteJobFailureAsync(ClaimedAnalysisJob job, string errorCode, string errorMessage, TimeSpan retryDelay, CancellationToken cancellationToken);
    Task<ObservationWriteResult> CreateObservationAsync(NewObservation observation, CancellationToken cancellationToken);
    Task<NearbyIssuesResponse> GetNearbyRoadIssuesAsync(LocationMeasurement measurement, DateTimeOffset now, CancellationToken cancellationToken);
    Task<SubmissionMatchesView?> GetSubmissionMatchesAsync(Guid submissionId, CancellationToken cancellationToken);
    Task<MatchDecisionResult> SubmitMatchDecisionAsync(SubmitMatchDecision decision, CancellationToken cancellationToken);
    Task<AdminApprovalResult> ApproveSubmissionAsync(AdminApproveSubmission approval, CancellationToken cancellationToken);
    Task<IReadOnlyList<AuthenticatedUser>> GetUsersForAdminAsync(CancellationToken cancellationToken);
}
