using Snugshelf.Addons.Abstractions;

namespace Snugshelf.Addons.Tmdb;

/// <summary>
/// The episode air dates of seasons, at most <see cref="AtOnce"/> asked at the same time per call. Every season that came is kept
/// for <see cref="KeepFor"/>, also when the call around it ends early, so the next call only asks for the missing ones.
/// </summary>
internal sealed class TmdbAiredSeasons(TmdbClient client, AddonContext context)
{
    public const int AtOnce = 4;

    /// <summary>The most seasons kept; the oldest go first.</summary>
    public const int Capacity = 5000;

    public static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(30);

    private sealed record Kept(IReadOnlyList<(int Episode, DateOnly AirDate)> Episodes, DateTimeOffset Until);

    private readonly Lock _gate = new();
    private readonly Dictionary<(string Series, int Season), Kept> _kept = [];

    // Every season is kept equally long, so the order of arrival is also the order of expiry.
    private readonly Queue<((string Series, int Season) Key, Kept Value)> _order = new();

    /// <summary>The episodes with an air date per season, in the order of <paramref name="seasons"/>; empty for a season TMDB does not know.</summary>
    public async Task<IReadOnlyList<(int Season, IReadOnlyList<(int Episode, DateOnly AirDate)> Episodes)>> GetAsync(
        string series, IReadOnlyList<int> seasons, CancellationToken cancellationToken)
    {
        var found = new (int, IReadOnlyList<(int, DateOnly)>)[seasons.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, seasons.Count),
            new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = cancellationToken },
            async (index, token) => found[index] = (seasons[index], await GetAsync(series, seasons[index], token).ConfigureAwait(false))).ConfigureAwait(false);
        return found;
    }

    private async Task<IReadOnlyList<(int Episode, DateOnly AirDate)>> GetAsync(string series, int season, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_kept.TryGetValue((series, season), out var kept) && kept.Until > context.TimeProvider.GetUtcNow())
                return kept.Episodes;
        }
        var episodes = await client.GetEpisodeAirDatesAsync(series, season, cancellationToken).ConfigureAwait(false) ?? [];
        Keep((series, season), episodes);
        return episodes;
    }

    private void Keep((string, int) key, IReadOnlyList<(int, DateOnly)> episodes)
    {
        lock (_gate)
        {
            var now = context.TimeProvider.GetUtcNow();
            var kept = new Kept(episodes, now + KeepFor);
            _kept[key] = kept;
            _order.Enqueue((key, kept));
            while (_order.TryPeek(out var oldest) && (oldest.Value.Until <= now || _order.Count > Capacity))
            {
                _order.Dequeue();
                if (_kept.TryGetValue(oldest.Key, out var current) && ReferenceEquals(current, oldest.Value))
                    _kept.Remove(oldest.Key);
            }
        }
    }
}
