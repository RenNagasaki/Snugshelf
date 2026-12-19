using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.Core.Integrations;

/// <summary>
/// Which *arr instance owns a local file (D145). Resolved live per snapshot, never stored: one bulk call per instance of a
/// content kind, Sonarr episode files only for ties. Implementation in <c>Integrations</c>, the rules in
/// <see cref="ArrOwnershipResolver"/>.
/// </summary>
public interface IArrOwnership
{
    /// <summary>
    /// A snapshot of every instance that fills <paramref name="content"/> (<see cref="ArrKinds.ForContent"/>). Instances
    /// that do not answer are part of it as not <c>Ok</c>.
    /// </summary>
    Task<IArrOwnershipSnapshot> LoadAsync(ContentKind content, CancellationToken cancellationToken);

    /// <summary>Per library: the instances of its content kind whose mapped root folders lie under or contain one of its folders.</summary>
    Task<IReadOnlyList<ArrLibraryCoverage>> GetLibraryCoverageAsync(CancellationToken cancellationToken);
}

/// <summary>Ownership of one content kind at one point in time. Caches Sonarr episode files it had to load for ties.</summary>
public interface IArrOwnershipSnapshot
{
    ContentKind Content { get; }

    /// <summary>
    /// <c>false</c> when an instance of the kind is not <see cref="ArrInstanceState.Ok"/>. A file can still resolve
    /// <see cref="ArrOwnershipStatus.Owned"/> through an exact file match; callers that act destructively require
    /// <c>true</c>.
    /// </summary>
    bool Complete { get; }

    /// <summary>The instances in the snapshot, in instance-id order.</summary>
    IReadOnlyList<ArrOwnershipInstanceInfo> Instances { get; }

    /// <summary>
    /// Monitored flag of a movie or series entry from the bulk call of the snapshot, <c>null</c> when the instance is not
    /// <see cref="ArrInstanceState.Ok"/> or does not know the entry.
    /// </summary>
    bool? IsMonitored(Guid instanceId, int entryId);

    /// <summary>One result per query, in query order.</summary>
    Task<IReadOnlyList<ArrOwnership>> ResolveAsync(IReadOnlyList<ArrOwnershipQuery> queries, CancellationToken cancellationToken);
}

public sealed record ArrOwnershipInstanceInfo(Guid InstanceId, string Name, ArrInstanceState State);

/// <summary>A local file to resolve, with the external ids of its top item (provider as in <c>ExternalId.Provider</c>).</summary>
public sealed record ArrOwnershipQuery(string LocalPath, IReadOnlyDictionary<string, string> ExternalIds);

public enum ArrOwnershipStatus
{
    /// <summary>Exactly one instance and entry own the file.</summary>
    Owned,

    /// <summary>No instance knows the file, and every instance answered.</summary>
    None,

    /// <summary>Several entries could own the file and no file match decides.</summary>
    Ambiguous,

    /// <summary>The snapshot cannot tell (instance not reachable, unmapped entry with the same id, contradicting ids).</summary>
    Unknown,
}

/// <summary>Result for one file. With <see cref="ArrOwnershipStatus.Owned"/>, <see cref="FileId"/> is set when the instance reported the file itself.</summary>
public sealed record ArrOwnership(ArrOwnershipStatus Status, Guid? InstanceId = null, int? EntryId = null, int? FileId = null)
{
    public static readonly ArrOwnership None = new(ArrOwnershipStatus.None);

    public static readonly ArrOwnership Ambiguous = new(ArrOwnershipStatus.Ambiguous);

    public static readonly ArrOwnership Unknown = new(ArrOwnershipStatus.Unknown);

    public static ArrOwnership Owned(Guid instanceId, int entryId, int? fileId = null) =>
        new(ArrOwnershipStatus.Owned, instanceId, entryId, fileId);
}

/// <summary>State of one instance in a snapshot. <see cref="KeyUnreadable"/> behaves like <see cref="Unreachable"/>.</summary>
public enum ArrInstanceState
{
    Ok,
    Unreachable,
    KeyUnreadable,
}

/// <summary>
/// A library of content kind <see cref="Content"/> is *arr-managed when <see cref="InstanceIds"/> is not empty (D145,
/// replaces the library setting of D12). <see cref="Complete"/> is <c>false</c> when an instance of the kind did not
/// answer. <see cref="Content"/> is <c>null</c> for library types without a content kind (clips).
/// </summary>
public sealed record ArrLibraryCoverage(Guid LibraryId, ContentKind? Content, IReadOnlyList<Guid> InstanceIds, bool Complete);
