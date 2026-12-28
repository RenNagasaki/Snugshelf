namespace Snugshelf.Addons.Abstractions.Feeds;

/// <summary>
/// Watched state and position of feed entries per user (contract 1.8.0, host service over the core table
/// <c>FeedEntryState</c>). Reads and writes only the states of the calling addon. An entry is named by its external id
/// (<see cref="FeedRules.ExternalIdPattern"/>, else <see cref="ArgumentException"/>) and needs no stored feed entry.
/// </summary>
public interface IAddonFeedStates
{
    /// <summary>The most entries of one read and rows of one page or batch; more throws <see cref="ArgumentOutOfRangeException"/>.</summary>
    public const int MaxPageSize = 500;

    /// <summary>The highest position (7 days).</summary>
    public const int MaxPositionSeconds = 7 * 24 * 3600;

    /// <summary>The user's states of the given entries (at most <see cref="MaxPageSize"/>), in no fixed order; an entry without a state is left out.</summary>
    Task<IReadOnlyList<AddonFeedState>> GetAsync(Guid userId, IReadOnlyCollection<string> externalIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Every state of the user, ordered by external id, after <paramref name="afterExternalId"/> when given, at most
    /// <paramref name="limit"/> (1..<see cref="MaxPageSize"/>).
    /// </summary>
    Task<AddonFeedStatePage> ListAsync(Guid userId, string? afterExternalId = null, int limit = 100, CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes the state of one entry and creates it when missing. <paramref name="watched"/> <c>true</c> keeps the time an
    /// entry was first watched, <c>false</c> clears it; <paramref name="positionSeconds"/> is 0 to
    /// <see cref="MaxPositionSeconds"/>. <c>null</c> leaves a value as it is.
    /// </summary>
    /// <returns>The new state; <c>null</c>, and nothing written, when the user does not exist.</returns>
    /// <exception cref="ArgumentException">Both values are <c>null</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The position is outside its range.</exception>
    Task<AddonFeedState?> SetAsync(Guid userId, string externalId, bool? watched, int? positionSeconds, CancellationToken cancellationToken = default);

    /// <summary>Deletes every state of the user and returns their number.</summary>
    Task<int> DeleteForUserAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes one batch of at most <paramref name="limit"/> (1..<see cref="MaxPageSize"/>) states of all users last changed
    /// before <paramref name="before"/> and returns their number; a full batch means more may remain.
    /// </summary>
    Task<int> DeleteOlderThanAsync(DateTimeOffset before, int limit = MaxPageSize, CancellationToken cancellationToken = default);
}

/// <summary>One user's state of a feed entry (contract 1.8.0); <see cref="WatchedAt"/> is <c>null</c> while it is not watched.</summary>
public sealed record AddonFeedState(string ExternalId, DateTimeOffset? WatchedAt, int? PositionSeconds, DateTimeOffset UpdatedAt);

/// <summary>One page of states (contract 1.8.0); <see cref="NextAfterExternalId"/> is <c>null</c> on the last page.</summary>
public sealed record AddonFeedStatePage(IReadOnlyList<AddonFeedState> States, string? NextAfterExternalId);
