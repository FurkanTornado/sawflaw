using SawFlaw.Domain;

var checks = new (string Name, bool Passed)[]
{
    ("processing queued to processing", StatusTransitions.CanTransition(ProcessingStatus.Queued, ProcessingStatus.Processing)),
    ("processing succeeds", StatusTransitions.CanTransition(ProcessingStatus.Processing, ProcessingStatus.Succeeded)),
    ("processing failure can be retried", StatusTransitions.CanTransition(ProcessingStatus.Failed, ProcessingStatus.Queued)),
    ("processing cannot skip directly to success", !StatusTransitions.CanTransition(ProcessingStatus.Queued, ProcessingStatus.Succeeded)),
    ("pending publication can enter review", StatusTransitions.CanTransition(PublicationStatus.Pending, PublicationStatus.Review)),
    ("review can publish", StatusTransitions.CanTransition(PublicationStatus.Review, PublicationStatus.Published)),
    ("rejected publication is terminal", !StatusTransitions.CanTransition(PublicationStatus.Rejected, PublicationStatus.Pending)),
    ("candidate list can await user", StatusTransitions.CanTransition(MatchStatus.CandidateFound, MatchStatus.AwaitingUser)),
    ("awaiting user can link only through explicit decision", StatusTransitions.CanTransition(MatchStatus.AwaitingUser, MatchStatus.LinkedExisting)),
    ("not checked cannot auto-link", !StatusTransitions.CanTransition(MatchStatus.NotChecked, MatchStatus.LinkedExisting)),
    ("new issue enters investigation", StatusTransitions.CanTransition(CaseStatus.New, CaseStatus.Investigating)),
    ("resolved issue remains historical", !StatusTransitions.CanTransition(CaseStatus.Resolved, CaseStatus.New)),
    ("submission identifier has a dedicated type", typeof(SubmissionId) != typeof(RoadIssueId)),
    ("report identifier has a dedicated type", typeof(ReportId) != typeof(ObservationId))
}.Concat(MatchingChecks.All()).Concat(PrimaryDetectionAndCropChecks.All()).ToArray();

foreach (var check in checks) Console.WriteLine($"{(check.Passed ? "PASS" : "FAIL")} {check.Name}");
Console.WriteLine($"RESULT {checks.Count(check => check.Passed)}/{checks.Length}");
return checks.All(check => check.Passed) ? 0 : 1;
