namespace Xuji.Core;

/// <summary>Current in-process observations, independent of whether a queue page is available.</summary>
public sealed record CreatorWorkflowRuntimeSnapshot(string Source,bool Current,DateTimeOffset CapturedAt,
    CreatorWorkflowGateSnapshot Gate,CreatorWorkflowStageSnapshot[] Stages){
    public CreatorWorkflowIssueSnapshot? LastIssue {get;init;}
    public CreatorWorkflowStartSnapshot? StartRequest {get;init;}
}

/// <summary>Retained start intent and its current prerequisite, independent of submission authorization.</summary>
public sealed record CreatorWorkflowStartSnapshot(bool Requested,string State,string Reason);

public sealed record CreatorWorkflowIssueSnapshot(DateTimeOffset At,string Stage,int Subject,int Episode,
    string Code,string Reason,bool Deferred);

public sealed record CreatorWorkflowGateSnapshot(string State,bool SubmissionBlocked,bool Armed,bool LoggedIn,
    bool GlobalPaused,string Reason,DateTimeOffset? QuotaUntil,DateTimeOffset? FrequencyUntil,
    DateTimeOffset? NextCheckAt);

/// <summary>Active=null explicitly means that this stage's instantaneous activity is not observed.
/// Enabled means its scheduler is armed; it never establishes that bytes are moving or work completed.</summary>
public sealed record CreatorWorkflowStageSnapshot(string Stage,string State,bool Enabled,bool? Active,
    string Message,DateTimeOffset ObservedAt,DateTimeOffset? NextCheckAt=null);
