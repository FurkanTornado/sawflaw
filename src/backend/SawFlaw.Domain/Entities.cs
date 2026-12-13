namespace SawFlaw.Domain;

// The public identifiers are intentionally distinct. They represent different
// records and lifecycles even though PostgreSQL stores each as a UUID.
public readonly record struct SubmissionId(Guid Value);
public readonly record struct RoadIssueId(Guid Value);
public readonly record struct ReportId(Guid Value);
public readonly record struct ObservationId(Guid Value);

public sealed record Submission(
    SubmissionId Id,
    Guid OwnerUserId,
    string IdempotencyKey,
    int CurrentMediaVersion,
    ProcessingStatus ProcessingStatus,
    PublicationStatus PublicationStatus,
    MatchStatus MatchStatus,
    DateTimeOffset CreatedAt);

public sealed record MediaAsset(
    Guid Id,
    SubmissionId SubmissionId,
    int Version,
    string StorageKey,
    string Sha256,
    string Visibility,
    DateTimeOffset CreatedAt);

public sealed record AnalysisRun(
    Guid Id,
    SubmissionId SubmissionId,
    int MediaVersion,
    int Attempt,
    ProcessingStatus Status,
    string? ModelVersion,
    DateTimeOffset CreatedAt);

public sealed record Detection(
    Guid Id,
    Guid AnalysisRunId,
    int DetectionIndex,
    decimal Confidence,
    decimal X,
    decimal Y,
    decimal Width,
    decimal Height);

public sealed record RoadIssue(
    RoadIssueId Id,
    CaseStatus Status,
    long Version,
    DateTimeOffset CreatedAt);

public sealed record Report(
    ReportId Id,
    RoadIssueId RoadIssueId,
    int Version,
    bool IsCurrent,
    DateTimeOffset? PublishedAt);

public sealed record Observation(
    ObservationId Id,
    RoadIssueId RoadIssueId,
    Guid UserId,
    string IdempotencyKey,
    DateTimeOffset CreatedAt);

public sealed record MatchCandidateSet(Guid Id, SubmissionId SubmissionId, int Version, DateTimeOffset CreatedAt);
public sealed record MatchCandidate(Guid Id, Guid CandidateSetId, RoadIssueId RoadIssueId, int Position);
public sealed record MatchDecision(Guid Id, SubmissionId SubmissionId, int CandidateListVersion, RoadIssueId? SelectedRoadIssueId, DateTimeOffset CreatedAt);
public sealed record Job(Guid Id, SubmissionId SubmissionId, int MediaVersion, string IdempotencyKey, ProcessingStatus Status);
public sealed record OutboxEvent(Guid Id, string EventKey, string EventType, DateTimeOffset CreatedAt);
public sealed record Notification(Guid Id, Guid RecipientUserId, Guid OutboxEventId, DateTimeOffset? ReadAt);
public sealed record AuditLog(Guid Id, string EventKey, Guid? ActorUserId, string EntityType, Guid EntityId, string Action, DateTimeOffset CreatedAt);
public sealed record ReviewAction(Guid Id, Guid AdminUserId, SubmissionId SubmissionId, string IdempotencyKey, DateTimeOffset CreatedAt);
