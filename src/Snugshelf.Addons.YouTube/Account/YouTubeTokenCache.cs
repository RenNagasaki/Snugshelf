namespace Snugshelf.Addons.YouTube;

/// <summary>A usable access token of an active link.</summary>
internal sealed record YouTubeAccess(Guid UserId, Guid LinkId, string Token)
{
    public override string ToString() => $"access of link {LinkId}";
}

/// <summary>
/// The access tokens, in memory only, until <see cref="Margin"/> before they expire. <see cref="Stamp"/> changes whenever
/// links or the OAuth client changed, so a token asked for before the change is not kept after it.
/// </summary>
internal sealed class YouTubeTokenCache(TimeProvider time)
{
    public static readonly TimeSpan Margin = TimeSpan.FromSeconds(60);

    private const int MaxTokens = 5000;

    private readonly YouTubeCache<Guid, (YouTubeAccess Access, DateTimeOffset ValidUntil)> _tokens = new(MaxTokens, time);
    private readonly Lock _gate = new();
    private long _stamp;

    /// <summary>Read it before the link and the client a token is asked for with.</summary>
    public long Stamp
    {
        get
        {
            lock (_gate)
                return _stamp;
        }
    }

    public YouTubeAccess? Find(Guid userId) =>
        _tokens.TryGet(userId, TimeSpan.MaxValue, out var cached) && cached.ValidUntil > time.GetUtcNow() ? cached.Access : null;

    /// <summary>Keeps the token unless something changed since <paramref name="stamp"/>.</summary>
    public void Keep(YouTubeAccess access, int expiresInSeconds, long stamp)
    {
        lock (_gate)
        {
            if (_stamp == stamp)
                Set(access, expiresInSeconds);
        }
    }

    /// <summary>The token of a link just made takes the place of the old one; without a token or after another change the user has none.</summary>
    public void Replace(Guid userId, YouTubeAccess? access, int expiresInSeconds, long stamp)
    {
        lock (_gate)
        {
            if (access is not null && _stamp == stamp)
                Set(access, expiresInSeconds);
            else
                _tokens.Remove(userId);
            _stamp++;
        }
    }

    public void Forget(Guid userId)
    {
        lock (_gate)
        {
            _stamp++;
            _tokens.Remove(userId);
        }
    }

    public void ForgetAll()
    {
        lock (_gate)
        {
            _stamp++;
            _tokens.Clear();
        }
    }

    /// <summary>Drops exactly this token, not a newer one another call has fetched since.</summary>
    public void Reject(YouTubeAccess access)
    {
        lock (_gate)
        {
            if (_tokens.TryGet(access.UserId, TimeSpan.MaxValue, out var cached) && cached.Access == access)
                _tokens.Remove(access.UserId);
        }
    }

    private void Set(YouTubeAccess access, int expiresInSeconds) =>
        _tokens.Set(access.UserId, (access, time.GetUtcNow() + TimeSpan.FromSeconds(expiresInSeconds) - Margin));
}
