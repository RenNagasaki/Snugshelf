namespace Snugshelf.Core.Entities;

/// <summary>
/// Eine Hintergrundaufgabe (Glossar „Aufgabe“, DATA_MODEL „Job“, D54). Gefiltert wird über <see cref="Kind"/>,
/// <see cref="State"/> und das Ziel (<see cref="TargetType"/>, <see cref="TargetId"/>), nie über <see cref="Parameters"/>.
/// </summary>
public sealed class Job : Entity
{
    public const int MaxErrorLength = 4000;

    public const int MaxResultLength = 20_000;

    /// <summary>Wert aus <see cref="Jobs.JobKinds"/>.</summary>
    public required string Kind { get; set; }

    public JobState State { get; set; }

    /// <summary>Wert aus <see cref="Jobs.JobTargetTypes"/>.</summary>
    public string? TargetType { get; set; }

    public Guid? TargetId { get; set; }

    /// <summary>JSON-Objekt mit allem, was der Job zum Wiederaufnehmen braucht.</summary>
    public string Parameters { get; set; } = "{}";

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>0 bis 1, leer solange unbekannt.</summary>
    public double? Progress { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>Stabiler Code oder Meldung (z. B. <c>db.restored</c>, <c>item.not_removed</c>).</summary>
    public string? Error { get; set; }

    /// <summary>
    /// JSON-Objekt mit Zählern des Laufs (<c>{"admin-notices": 12}</c>), leer solange der Handler keine meldet
    /// (<see cref="Jobs.IJobContext.SetResult"/>, D65). Geschrieben mit dem Endzustand, auch bei <c>Failed</c>.
    /// </summary>
    public string? Result { get; set; }
}

/// <summary>Zustände (DATA_MODEL). <see cref="WaitingForApproval"/> nimmt der Scheduler nie auf.</summary>
public enum JobState
{
    Queued,
    WaitingForApproval,
    Running,
    Succeeded,
    Failed,
    Interrupted,
}
