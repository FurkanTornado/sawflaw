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
