using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;

namespace Snugshelf.Integrations.Sync;

/// <summary>The pure rules of the request sync (D146, REQUESTS "Sync").</summary>
public static class RequestSyncRules
{
    /// <summary>
    /// The requested aired episodes of a show, season to episode numbers; <c>null</c> when a requested season has no aired
    /// episode, because such a season never counts as present.
    /// </summary>
    public static IReadOnlyDictionary<int, IReadOnlyCollection<int>>? AiredEpisodes(MediaRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = new Dictionary<int, IReadOnlyCollection<int>>();
        foreach (var season in request.Seasons ?? [])
        {
            if (request.AiredEpisodes?.GetValueOrDefault(season) is not { Count: > 0 } episodes)
                return null;
            result[season] = episodes;
        }
        return result.Count == 0 ? null : result;
    }

    /// <summary>The title is present locally in the request quality: the movie, or every requested season of a show.</summary>
    public static bool LocallyPresent(MediaRequest request, TitlePresence presence)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(presence);
        if (request.Kind == DiscoverKind.Movie)
            return presence.Title == LocalPresence.Full;
        return request.Seasons is { Count: > 0 } seasons
            && seasons.All(s => presence.Seasons.GetValueOrDefault(s, LocalPresence.None) == LocalPresence.Full);
    }

    /// <summary>A sent show with a requested season without aired episodes gets new TMDB data at most once a day.</summary>
    public static bool NeedsAiredRefresh(MediaRequest request, DateTimeOffset now, TimeSpan interval)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Kind != DiscoverKind.Show || request.Seasons is not { Count: > 0 } seasons)
            return false;
        if (seasons.All(s => request.AiredEpisodes?.GetValueOrDefault(s) is { Count: > 0 }))
            return false;
        return request.AiredEpisodesAt is not { } at || now - at >= interval;
    }
}
