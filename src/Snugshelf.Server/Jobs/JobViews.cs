using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;

namespace Snugshelf.Server.Jobs;

/// <summary>Ein Job, wie ihn <c>/jobs</c> und das SSE-Event <c>job</c> zeigen. <c>Parameters</c> bleiben intern.</summary>
public sealed record JobView(
    Guid Id,
    string Kind,
    JobState State,
    string? TargetType,
    Guid? TargetId,
    double? Progress,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    string? Error)
{
    public static JobView From(Job job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return new(job.Id, job.Kind, job.State, job.TargetType, job.TargetId, job.Progress, job.CreatedAt, job.StartedAt, job.FinishedAt, job.Error);
    }
}

/// <summary>SSE <c>job</c> (nur Admins, <c>EventVisibility</c>): angelegt, Zustand oder Fortschritt geändert.</summary>
public sealed record JobChanged(JobView Job) : IClientEvent
{
    public string EventType => ClientEventTypes.Job;

    public object Data => Job;
}
