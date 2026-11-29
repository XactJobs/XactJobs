namespace XactJobs.UI.Services.Models;

public record PeriodicJobDto
{
    public string Id { get; init; } = "";
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
    public string CronExpression { get; init; } = "";
    /// <summary>The time zone of the cron expression (an IANA id), or null for UTC.</summary>
    public string? TimeZone { get; init; }

    /// <summary>The local times the job doesn't run at (dates and daily time ranges), or null.</summary>
    public string? Exclusions { get; init; }

    /// <summary>The only hosts whose workers may claim the job's runs, as stored (<c>;host-a;host-b;</c>), or null for any host.</summary>
    public string? HostsAllowed { get; init; }

    /// <summary>The hosts whose workers must not claim the job's runs, as stored (<c>;host-a;host-b;</c>), or null.</summary>
    public string? HostsForbidden { get; init; }
    public string TypeName { get; init; } = "";
    public string MethodName { get; init; } = "";
    public string Queue { get; init; } = "";
    public bool IsActive { get; init; }
    public int Version { get; init; }
    /// <summary>The state the last completed run left for the next one, if any.</summary>
    public string? State { get; init; }
    /// <summary>The scheduled time of the pending run of the current version, if any.</summary>
    public DateTime? NextRunAt { get; init; }
    /// <summary>A run of the current version is leased by a worker.</summary>
    public bool IsRunning { get; init; }

    public string DisplayTypeName => DisplayNames.Type(TypeName);

    public string DisplayMethodName => DisplayNames.Method(MethodName);
    public string DisplayQueue => DisplayNames.Queue(Queue);
}
