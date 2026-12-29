using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.YouTube;

/// <summary>
/// Writes that belong to one link: a transaction that holds the link row first, so an unlink or a new link either waits for
/// it or makes it write nothing.
/// </summary>
internal sealed class YouTubeLinkedWrites(YouTubeLinkStore links, IAddonTransactions transactions)
{
    private const string StoreLimitCode = "addon.store_limit";

    /// <summary>
    /// Runs <paramref name="write"/> while the link <paramref name="linkId"/> exists and commits when it returns
    /// <see cref="YouTubeWrite.Done"/>. Inside it only the bound services may write and nothing may use the network.
    /// </summary>
    public async Task<YouTubeWrite> RunAsync(Guid userId, Guid linkId, Func<AddonTransaction, CancellationToken, Task<YouTubeWrite>> write,
        CancellationToken cancellationToken)
    {
        var outcome = YouTubeWrite.Busy;
        await transactions.RunAsync(async (transaction, stop) =>
        {
            outcome = await RunBoundAsync(transaction.Store, userId, linkId, () => write(transaction, stop), stop).ConfigureAwait(false);
            return outcome == YouTubeWrite.Done;
        }, cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    /// <summary>The same inside the caller's transaction, to which <paramref name="bound"/> belongs (retention).</summary>
    public async Task<YouTubeWrite> RunBoundAsync(IAddonStore bound, Guid userId, Guid linkId, Func<Task<YouTubeWrite>> write, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);
        var held = await links.HoldAsync(bound, userId, linkId, cancellationToken).ConfigureAwait(false);
        return held == YouTubeWrite.Done ? await write().ConfigureAwait(false) : held;
    }

    /// <summary>
    /// The result of an operation whose write did not happen: 409 <c>youtube.not_linked</c>, <c>youtube.busy</c> or the store
    /// limit, which only <see cref="Answer"/> turns into the right answer.
    /// </summary>
    public static YouTubeResult<T> Failure<T>(YouTubeWrite outcome) => outcome switch
    {
        YouTubeWrite.Refused => YouTubeResult<T>.Fail(409, YouTubeErrors.NotLinked),
        YouTubeWrite.Busy => YouTubeResult<T>.Fail(409, YouTubeErrors.Busy),
        YouTubeWrite.Full => YouTubeResult<T>.Fail(409, StoreLimitCode),
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "The write happened."),
    };

    /// <summary>The answer of an operation that writes: the store limit is a problem of the host, whose code no problem of the addon can carry.</summary>
    public static AddonResult Answer<T>(YouTubeResult<T> result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Code == StoreLimitCode ? AddonResult.StoreLimit() : result.ToAddonResult();
    }
}
