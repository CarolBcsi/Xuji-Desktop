# src/Xuji.Core/CreatorWorkflowRuntimeSnapshot.cs

- CreatorWorkflowRuntimeSnapshot · class · L4-L8 — public sealed record CreatorWorkflowRuntimeSnapshot(string Source,bool Current,DateTimeOffset CapturedAt,
- LastIssue · variable · L6-L6 — public CreatorWorkflowIssueSnapshot? LastIssue {get;init;}
- StartRequest · variable · L7-L7 — public CreatorWorkflowStartSnapshot? StartRequest {get;init;}
- CreatorWorkflowStartSnapshot · class · L11-L11 — public sealed record CreatorWorkflowStartSnapshot(bool Requested,string State,string Reason);
- CreatorWorkflowIssueSnapshot · class · L13-L14 — public sealed record CreatorWorkflowIssueSnapshot(DateTimeOffset At,string Stage,int Subject,int Episode,
- CreatorWorkflowGateSnapshot · class · L16-L18 — public sealed record CreatorWorkflowGateSnapshot(string State,bool SubmissionBlocked,bool Armed,bool LoggedIn,
- CreatorWorkflowStageSnapshot · class · L22-L23 — public sealed record CreatorWorkflowStageSnapshot(string Stage,string State,bool Enabled,bool? Active,
