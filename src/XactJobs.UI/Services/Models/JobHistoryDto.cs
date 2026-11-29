namespace XactJobs.UI.Services.Models;

public record JobHistoryDto
{
    public long Id { get; init; }
    public DateTime ProcessedAt { get; init; }
    public DateTime ScheduledAt { get; init; }
    public XactJobStatus Status { get; init; }
    public string TypeName { get; init; } = "";
    public string MethodName { get; init; } = "";
    public string Queue { get; init; } = "";
    public int ErrorCount { get; init; }
    public string? ErrorMessage { get; init; }
    public string? ErrorStackTrace { get; init; }
    public string? PeriodicJobId { get; init; }
    public Guid? BatchId { get; init; }
    public Guid? AwaitsBatchId { get; init; }
    public XactJobContinuation? ContinuationCondition { get; init; }

    /// <summary>
    /// The time the job was originally scheduled for, if it differs from <see cref="ScheduledAt"/>: a retry, or a run moved to now.
    /// The job gets it as XactJobContext.OriginallyScheduledAt.
    /// </summary>
    public DateTime? OriginallyScheduledAt { get; init; }

    /// <summary>The only hosts whose workers may claim the job, as stored (<c>;host-a;host-b;</c>), or null for any host.</summary>
    public string? HostsAllowed { get; init; }

    /// <summary>The hosts whose workers must not claim the job, as stored (<c>;host-a;host-b;</c>), or null.</summary>
    public string? HostsForbidden { get; init; }

    /// <summary>A run of a periodic job: the state it started with.</summary>
    public string? PreviousState { get; init; }

    /// <summary>A run of a periodic job: the state after it (the same as <see cref="PreviousState"/>, unless it completed and set one).</summary>
    public string? State { get; init; }

    public bool HasState => PreviousState != null || State != null;

    /// <summary>
    /// Failed and cancelled jobs can be run again, and so can skipped jobs that aren't runs of a periodic job (continuations whose
    /// condition wasn't met, jobs a filter skipped). Not a run of a periodic job with a state: it would run as a one-off job, without
    /// its state.
    /// </summary>
    public bool CanRetry => IsRetryableStatus && !HasState;

    /// <summary>Failed, cancelled, or a skipped job that isn't a periodic run: what Retry is for, state or not.</summary>
    public bool IsRetryableStatus => Status == XactJobStatus.Cancelled || IsSkippedJob;

    /// <summary>Skipped, and not a periodic run (those are skipped while their periodic job is paused or changed).</summary>
    public bool IsSkippedJob => Status == XactJobStatus.Skipped && PeriodicJobId == null;
    public string? DisplayCondition => DisplayNames.Condition(ContinuationCondition);
    public string DisplayTypeName => DisplayNames.Type(TypeName);

    public string DisplayMethodName => DisplayNames.Method(MethodName);
    public string DisplayQueue => DisplayNames.Queue(Queue);
}
