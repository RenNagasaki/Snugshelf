using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;

namespace Snugshelf.Metadata.Discover;

/// <summary>State per quality of Discover cards and of the request dialog (D146 "Status per quality"). Pure.</summary>
public static class DiscoverStates
{
    /// <summary>
    /// A Discover card: shows follow the card rule, because a card has no TMDB episode data. A held title (D148) counts like
    /// an open request of its quality.
    /// </summary>
    public static Availability Card(
        LocalTitle local, IReadOnlyCollection<OpenTitleRequest> requests, IEnumerable<RequestDownload> downloads, IReadOnlyCollection<HeldTitle> held)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(held);
        return RequestAvailability.Of(local.Presence(false, null).Title, local.Presence(true, null).Title, [.. requests.Select(r => r.Request)], downloads, held);
    }

    /// <summary>
    /// The request dialog: the title and each TMDB season by the exact aired-episode rule. The title counts the seasons above 0
    /// that have aired episodes; a season's requested or downloading state comes only from requests and held titles (D148) that
    /// list it.
    /// </summary>
    public static (Availability Title, IReadOnlyList<DiscoverSeasonView> Seasons) Title(
        LocalTitle local, IReadOnlyList<DiscoverSeason> seasons, IReadOnlyCollection<OpenTitleRequest> requests, IReadOnlyCollection<RequestDownload> downloads,
        IReadOnlyCollection<HeldTitle> held)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(seasons);
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(downloads);
        ArgumentNullException.ThrowIfNull(held);
        var all = requests.Select(r => r.Request).ToList();
        if (local.Kind == DiscoverKind.Movie)
            return (RequestAvailability.Of(local.Presence(false, null).Title, local.Presence(true, null).Title, all, downloads, held), []);
        var aired = seasons.ToDictionary(s => s.Number, s => (IReadOnlyCollection<int>)(s.AiredEpisodes ?? []));
        var standard = local.Presence(false, aired);
        var uhd = local.Presence(true, aired);
        var counted = seasons.Where(s => s.Number > 0 && s.AiredEpisodes is { Count: > 0 }).Select(s => s.Number).ToList();
        var title = RequestAvailability.Of(Over(standard, counted), Over(uhd, counted), all, downloads, held);
        var views = seasons.Select(s =>
        {
            var listing = requests.Where(r => r.Seasons?.Contains(s.Number) == true).Select(r => r.Request).ToList();
            var holding = held.Where(h => h.Seasons?.Contains(s.Number) == true).ToList();
            var state = RequestAvailability.Of(standard.Seasons[s.Number], uhd.Seasons[s.Number], listing, downloads, holding);
            return new DiscoverSeasonView(s.Number, s.Name, s.EpisodeCount, s.AirDate, state.Standard.State, state.Uhd.State);
        }).ToList();
        return (title, views);
    }

    private static LocalPresence Over(TitlePresence presence, IReadOnlyList<int> seasons)
    {
        if (seasons.Count == 0)
            return LocalPresence.None;
        var states = seasons.Select(s => presence.Seasons[s]).ToList();
        return states.All(s => s == LocalPresence.Full) ? LocalPresence.Full
            : states.Any(s => s != LocalPresence.None) ? LocalPresence.Partial
            : LocalPresence.None;
    }
}
