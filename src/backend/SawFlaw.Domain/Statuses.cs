namespace SawFlaw.Domain;

public enum ProcessingStatus { Queued, Processing, Succeeded, Failed }

public enum PublicationStatus { Pending, Review, Published, Rejected }

public enum MatchStatus
{
    NotChecked,
    NoCandidate,
    CandidateFound,
    AwaitingUser,
    LinkedExisting,
    ConfirmedDifferent,
    ManualReview
}

public enum CaseStatus { New, Investigating, Resolved, Archived }

/// <summary>
/// Defines the status changes implemented by the G03 backend foundation.
/// Retry thresholds and scheduling remain outside the domain contract.
/// </summary>
public static class StatusTransitions
{
    public static bool CanTransition(ProcessingStatus from, ProcessingStatus to) => (from, to) switch
    {
        (ProcessingStatus.Queued, ProcessingStatus.Processing) => true,
        (ProcessingStatus.Processing, ProcessingStatus.Succeeded or ProcessingStatus.Failed) => true,
        (ProcessingStatus.Failed, ProcessingStatus.Queued) => true,
        _ => false
    };

    public static bool CanTransition(PublicationStatus from, PublicationStatus to) => (from, to) switch
    {
        (PublicationStatus.Pending, PublicationStatus.Review or PublicationStatus.Published or PublicationStatus.Rejected) => true,
        (PublicationStatus.Review, PublicationStatus.Pending or PublicationStatus.Published or PublicationStatus.Rejected) => true,
        (PublicationStatus.Published, PublicationStatus.Review or PublicationStatus.Rejected) => true,
        _ => false
    };

    public static bool CanTransition(MatchStatus from, MatchStatus to) => (from, to) switch
    {
        (MatchStatus.NotChecked, MatchStatus.NoCandidate or MatchStatus.CandidateFound or MatchStatus.ManualReview) => true,
        (MatchStatus.NoCandidate, MatchStatus.CandidateFound or MatchStatus.ManualReview) => true,
        (MatchStatus.CandidateFound, MatchStatus.AwaitingUser or MatchStatus.LinkedExisting or MatchStatus.ConfirmedDifferent or MatchStatus.ManualReview) => true,
        (MatchStatus.AwaitingUser, MatchStatus.CandidateFound or MatchStatus.LinkedExisting or MatchStatus.ConfirmedDifferent or MatchStatus.ManualReview) => true,
        (MatchStatus.ConfirmedDifferent, MatchStatus.CandidateFound or MatchStatus.ManualReview) => true,
        (MatchStatus.ManualReview, MatchStatus.CandidateFound) => true,
        _ => false
    };

    public static bool CanTransition(CaseStatus from, CaseStatus to) => (from, to) switch
    {
        (CaseStatus.New, CaseStatus.Investigating) => true,
        (CaseStatus.Investigating, CaseStatus.Resolved) => true,
        (CaseStatus.Resolved, CaseStatus.Archived) => true,
        _ => false
    };
}
