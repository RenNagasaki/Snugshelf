using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Abstractions.Managers;

/// <summary>An action kind (<see cref="ServiceRules.ActionKindPattern"/>) and the name audit entries show for it (<c>Detail.kind</c>).</summary>
public sealed record ManagerActionKind(string Kind, string AuditDetailName);

/// <summary>A library to cover: its id and its folders (local paths).</summary>
public sealed record ManagerLibrary(Guid Id, IReadOnlyList<string> Folders);

/// <summary>
/// The services that cover a library; <see cref="Complete"/> is <c>false</c> when a service did not answer, so the
/// coverage may miss one.
/// </summary>
public sealed record ManagerCoverage(Guid LibraryId, IReadOnlyList<Guid> ServiceIds, bool Complete);

/// <summary>A service of a snapshot: <see cref="Answered"/> <c>false</c> with a <see cref="Code"/> for the log when it did not answer.</summary>
public sealed record ManagerServiceState(Guid ServiceId, bool Answered, string? Code = null);

/// <summary>A local file to resolve, with the external ids of its top item (provider as in <c>ExternalId.Provider</c>).</summary>
public sealed record OwnershipQuery(string LocalPath, IReadOnlyDictionary<string, string> ExternalIds);

public enum OwnershipStatus
{
    /// <summary>Exactly one service and entry own the file.</summary>
    Owned,

    /// <summary>No service knows the file, and every service answered.</summary>
    None,

    /// <summary>Several entries could own the file and no file match decides.</summary>
    Ambiguous,

    /// <summary>The snapshot cannot tell (a service did not answer, contradicting ids).</summary>
    Unknown,
}

/// <summary>
/// The owner of one file. With <see cref="OwnershipStatus.Owned"/>, <see cref="ServiceId"/> and <see cref="EntryKey"/> are
/// set and <see cref="FileKey"/> when the service reported the file itself.
/// </summary>
public sealed record OwnershipResult
{
    private OwnershipResult(OwnershipStatus status, Guid? serviceId, string? entryKey, string? fileKey)
    {
        Status = status;
        ServiceId = serviceId;
        EntryKey = entryKey;
        FileKey = fileKey;
    }

    public static OwnershipResult None { get; } = new(OwnershipStatus.None, null, null, null);

    public static OwnershipResult Ambiguous { get; } = new(OwnershipStatus.Ambiguous, null, null, null);

    public static OwnershipResult Unknown { get; } = new(OwnershipStatus.Unknown, null, null, null);

    public OwnershipStatus Status { get; }

    public Guid? ServiceId { get; }

    public string? EntryKey { get; }

    public string? FileKey { get; }

    public static OwnershipResult Owned(Guid serviceId, string entryKey, string? fileKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryKey);
        return new OwnershipResult(OwnershipStatus.Owned, serviceId, entryKey, fileKey);
    }
}

/// <summary>A season (<see cref="SeasonNumber"/>) or an episode (also <see cref="EpisodeNumber"/>) of an entry.</summary>
public sealed record ManagerMonitorRef(string EntryKey, int SeasonNumber, int? EpisodeNumber = null);

/// <summary>The monitored flag of a reference; <c>null</c> when the service does not know it.</summary>
public sealed record ManagerMonitorState(ManagerMonitorRef Reference, bool? Monitored);

/// <summary>The levels of a <see cref="ManagerScope"/>.</summary>
public static class ManagerScopeLevels
{
    /// <summary>The whole entry (a movie, a series).</summary>
    public const string Entry = "entry";

    /// <summary>One season of a series entry.</summary>
    public const string Season = "season";

    /// <summary>One episode of a series entry.</summary>
    public const string Episode = "episode";

    public static bool IsKnown(string? value) => value is Entry or Season or Episode;
}

/// <summary>
/// What part of an entry a deletion covers: <see cref="ManagerScopeLevels.Entry"/> without numbers,
/// <see cref="ManagerScopeLevels.Season"/> with <see cref="SeasonNumber"/>, <see cref="ManagerScopeLevels.Episode"/> with
/// both numbers.
/// </summary>
public sealed record ManagerScope
{
    private ManagerScope(string level, int? seasonNumber, int? episodeNumber)
    {
        Level = level;
        SeasonNumber = seasonNumber;
        EpisodeNumber = episodeNumber;
    }

    public static ManagerScope Entry { get; } = new(ManagerScopeLevels.Entry, null, null);

    public string Level { get; }

    public int? SeasonNumber { get; }

    public int? EpisodeNumber { get; }

    public static ManagerScope Season(int seasonNumber) => new(ManagerScopeLevels.Season, seasonNumber, null);

    public static ManagerScope Episode(int seasonNumber, int episodeNumber) => new(ManagerScopeLevels.Episode, seasonNumber, episodeNumber);
}

/// <summary>A file of an entry: <see cref="LocalPath"/> mapped to the server's view, <c>null</c> when it cannot be mapped.</summary>
public sealed record ManagerFile(string FileKey, string? LocalPath, long Size, int? SeasonNumber);

/// <summary>
/// A follow-up action the host stores after a deletion and runs later through <see cref="IMediaManager.RunActionAsync"/>:
/// a declared <see cref="Kind"/> and the manager's own payload JSON (at most 20000 characters).
/// </summary>
public sealed record ManagerPendingAction(string Kind, string PayloadJson);

/// <summary>The files of an entry in a scope and the follow-up action that fits it (<c>null</c> for none).</summary>
public sealed record ManagerEntryFiles(IReadOnlyList<ManagerFile> Files, ManagerPendingAction? PendingAction);

public enum ManagerEntryRemoval
{
    Removed,

    /// <summary>The settings keep the entry, or the service still reports files of it.</summary>
    Kept,
}

public enum ManagerCallStatus
{
    Ok,

    /// <summary>The service answered but does not know the entry, season, episode or file (any more).</summary>
    EntryNotFound,

    /// <summary>The service did not answer or refused the call.</summary>
    Unavailable,
}

/// <summary>The outcome of a media manager call on one service; <see cref="Code"/> is the manager's code for the log, not with <c>Ok</c>.</summary>
public sealed record ManagerCallResult<T>
{
    private ManagerCallResult(ManagerCallStatus status, T? value, string? code)
    {
        Status = status;
        Value = value;
        Code = code;
    }

    public ManagerCallStatus Status { get; }

    public T? Value { get; }

    public string? Code { get; }

    public bool IsOk => Status == ManagerCallStatus.Ok;

    public static ManagerCallResult<T> Ok(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new ManagerCallResult<T>(ManagerCallStatus.Ok, value, null);
    }

    public static ManagerCallResult<T> EntryNotFound(string? code = null) => new(ManagerCallStatus.EntryNotFound, default, code);

    public static ManagerCallResult<T> Unavailable(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return new ManagerCallResult<T>(ManagerCallStatus.Unavailable, default, code);
    }
}
