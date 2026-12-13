namespace SawFlaw.Application;

public sealed record AuthenticatedUser(Guid Id, string Email, IReadOnlyList<string> Roles);
public sealed record UserCredential(Guid Id, string Email, string PasswordHash, IReadOnlyList<string> Roles, bool IsActive);
public sealed record PublicReport(Guid Id, Guid RoadIssueId, double Latitude, double Longitude, DateTimeOffset PublishedAt);
public sealed record OwnedSubmission(Guid Id, Guid OwnerUserId, string ProcessingStatus, string PublicationStatus, string MatchStatus, int CurrentMediaVersion, DateTimeOffset CreatedAt);
public sealed record NewUser(string Email, string PasswordHash);
public sealed record NewObservation(Guid RoadIssueId, Guid UserId, string IdempotencyKey, double Latitude, double Longitude, DateTimeOffset MeasuredAt, double AccuracyMeters);
public sealed record ObservationWrite(Guid Id, bool WasCreated);

public enum RegistrationResult { Created, EmailAlreadyExists }
public enum ObservationWriteResultKind { Created, Existing, Conflict, RoadIssueNotFound }
public sealed record ObservationWriteResult(ObservationWriteResultKind Kind, Guid? ObservationId = null);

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
    int? ConfiguredMaxAttempts);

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
    int Height);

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
    string? ErrorCode = null);

public sealed record InferenceCancellationResult(bool TerminationConfirmed, string State);

public sealed record MediaReconciliationReport(
    int StagingOrphansRemoved,
    int PrivateOrphansRemoved,
    int MissingCommittedAssets,
    IReadOnlyList<string> RemovedKeys,
    IReadOnlyList<string> MissingKeys);

public interface IMediaValidator
{
    MediaValidationOutcome Validate(string? declaredContentType, ReadOnlySpan<byte> payload, MediaValidationOptions options);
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
    Task<PrivateMediaAssetRecord?> GetPrivateMediaAssetAsync(Guid submissionId, int version, CancellationToken cancellationToken);
    Task<IReadOnlySet<string>> ListCommittedStorageKeysAsync(CancellationToken cancellationToken);
    Task<JobClaimResult> ClaimNextJobAsync(string workerId, TimeSpan leaseDuration, int defaultMaxAttempts, CancellationToken cancellationToken);
    Task<bool> RenewJobLeaseAsync(Guid jobId, string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken);
    Task<bool> CompleteJobSuccessAsync(ClaimedAnalysisJob job, InferenceResponse response, CancellationToken cancellationToken);
    Task<bool> CompleteJobFailureAsync(ClaimedAnalysisJob job, string errorCode, string errorMessage, TimeSpan retryDelay, CancellationToken cancellationToken);
    Task<ObservationWriteResult> CreateObservationAsync(NewObservation observation, CancellationToken cancellationToken);
    Task<IReadOnlyList<AuthenticatedUser>> GetUsersForAdminAsync(CancellationToken cancellationToken);
}
