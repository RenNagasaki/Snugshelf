namespace Snugshelf.Addons.Abstractions.Managers;

/// <summary>
/// Ownership of one content kind at one point in time, from one bulk load per service. <see cref="Complete"/> is
/// <c>false</c> when a service did not answer; a file can still resolve <see cref="OwnershipStatus.Owned"/> through an
/// exact file match, but callers that act destructively require <c>true</c>. The snapshot outlives the scope it was
/// loaded in: it holds its data and uses no scoped service after the load.
/// </summary>
public interface IOwnershipSnapshot
{
    bool Complete { get; }

    /// <summary>Every service of the snapshot with whether it answered.</summary>
    IReadOnlyList<ManagerServiceState> Services { get; }

    /// <summary>One result per query, in query order.</summary>
    Task<IReadOnlyList<OwnershipResult>> ResolveAsync(IReadOnlyList<OwnershipQuery> queries, CancellationToken cancellationToken);

    /// <summary>The monitored flag of a whole entry from the snapshot's bulk load; <c>null</c> when unknown.</summary>
    bool? IsMonitored(Guid serviceId, string entryKey);

    /// <summary>Monitored flags of seasons and episodes of entries of one service; one state per reference asked.</summary>
    Task<ManagerCallResult<IReadOnlyList<ManagerMonitorState>>> GetMonitoredAsync(Guid serviceId, IReadOnlyList<ManagerMonitorRef> references,
        CancellationToken cancellationToken);
}

