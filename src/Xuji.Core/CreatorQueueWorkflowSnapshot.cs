namespace Xuji.Core;

/// <summary>Stable state codes used by the desktop snapshot and its read-only MCP projection.</summary>
public static class CreatorQueueWorkflowStates
{
    public const string WaitingDownload="waitingDownload";
    public const string Downloading="downloading";
    public const string WaitingRender="waitingRender";
    public const string Rendering="rendering";
    public const string Ready="ready";
    public const string Preparing="preparing";
    public const string Transmitting="transmitting";
    public const string Editing="editing";
    public const string AwaitingReceipt="awaitingReceipt";
    public const string Membership="membership";
    public const string Parked="parked";
    public const string Removed="removed";
    public const string Blocked="blocked";
    public const string MetadataWait="metadataWait";
    public const string Completed="completed";
    public const string Unknown="unknown";
    public const string NotObserved="notObserved";
}

/// <summary>Read-only copy of the desktop's current, in-memory upload plan.</summary>
public sealed record CreatorQueueWorkflowSnapshot(
    string Source,
    DateTimeOffset CapturedAt,
    DateTimeOffset? DirectoryCapturedAt,
    long? AccountUid,
    bool AccountSynchronized,
    bool Available,
    bool IsRanking,
    bool RankingFailed,
    string State,
    string PriorityMode,
    string PriorityLabel,
    string EpisodeOrder,
    string CurrentKind,
    int? CurrentEpisode,
    string? CurrentCollection,
    string CurrentReason,
    int TotalCount,
    int GroupCount,
    int ExecutableCount,
    int RemovedCount,
    int WaitingDownloadCount,
    int WaitingRenderCount,
    int HeldCount,
    int NeedsReviewCount,
    int MetadataWaitCount,
    int LocalFileCount,
    int OccupiedCount,
    int NativeHeldCount,
    int ItemOffset,
    int ItemPageSize,
    bool ItemsHaveMore,
    int GroupOffset,
    int GroupPageSize,
    bool GroupsHaveMore,
    CreatorQueueWorkflowGroup[] Groups,
    CreatorQueueWorkflowItem[] Items)
{
    public const int MaxPageSize=20;
    public CreatorQueueLocalCandidateSnapshot? LocalCandidate { get; init; }

    public static CreatorQueueWorkflowSnapshot Empty => new(
        "desktop_memory", DateTimeOffset.UtcNow, null, null, false, false, false, false,
        "未同步", "Normal", "常规顺序", "同番最新集优先", "", null, null, "",
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, false, 0, 0, false, [], []);
}

/// <summary>Observed local render candidate. Candidate presence is separate from active work and automatic authorization.</summary>
public sealed record CreatorQueueLocalCandidateSnapshot(
    bool HasCandidate,
    bool Active,
    bool AutomaticallyEligible,
    bool ManuallyEligible,
    string State,
    string Stage,
    string Show,
    int Episode,
    string Collection,
    string Kind,
    string SourceFileName,
    string OutputFileName,
    string BlockingReason,
    int PendingCount);

public sealed record CreatorQueueWorkflowGroup(
    string Collection,
    string Show,
    int TotalCount,
    int ExecutableCount,
    int RemovedCount,
    int WaitingDownloadCount,
    int WaitingRenderCount,
    int HeldCount,
    int NeedsReviewCount,
    int MetadataWaitCount);

/// <summary>One planned episode or a show-level metadata placeholder. Paths are reduced to leaf names.
/// State is a stable workflow category; Stage is the precise observed stage or notObserved when this
/// panel has no live source for it. This snapshot never infers active download/render work.</summary>
public sealed record CreatorQueueWorkflowItem(
    int Index,
    string Show,
    int Episode,
    string Collection,
    string Title,
    string State,
    string Stage,
    int? ExecutionSequence,
    int? RemovedSequence,
    string PriorityReason,
    string BlockingReason,
    string SourceFileName,
    string OutputFileName,
    string RenderState,
    string UploadState,
    bool Enabled,
    bool HasReceipt,
    bool Review,
    bool Active)
{
    /// <summary>Short-lived opaque command key populated only for an editable local queue row.</summary>
    public string? ControlKey { get; init; }
}
