using Snugshelf.Core.Entities;
using Snugshelf.Core.Media;

namespace Snugshelf.Core.Requests;

/// <summary>State of one quality of a title for the viewer.</summary>
public enum QualityState
{
    None,

    /// <summary>Shows: some, not all, seasons or episodes are present in this quality.</summary>
    Partial,

    /// <summary>An open request (pending, approved or sent) of this quality.</summary>
    Requested,

    /// <summary>The *arr queue holds a download for the request of this quality.</summary>
    Downloading,

    Available,
}

public sealed record QualityAvailability(QualityState State, double? Progress = null)
{
    public static QualityAvailability None { get; } = new(QualityState.None);
}

/// <summary>Standard and 4K (D146 "Status per quality").</summary>
public sealed record Availability(QualityAvailability Standard, QualityAvailability Uhd)
{
    public static Availability None { get; } = new(QualityAvailability.None, QualityAvailability.None);
}

public enum LocalPresence
{
    None,
    Partial,
    Full,
}

/// <summary>Width and height of a local version.</summary>
public sealed record VersionSize(int? Width, int? Height)
{
    public bool Matches(bool is4K) => VideoQuality.Is4K(Width, Height) == is4K;
}

/// <summary>An open request of the title as availability sees it.</summary>
public sealed record OpenRequest(bool Is4K, MediaRequestStatus Status, Guid? ServiceId, string? EntryKey, DateTimeOffset CreatedAt);

/// <summary>A queue record of an *arr entry (in memory, <see cref="IRequestDownloads"/>).</summary>
public sealed record RequestDownload(Guid ServiceId, string EntryKey, double Progress, DateTimeOffset? EstimatedCompletion);

/// <summary>Availability rules (D146). Pure.</summary>
public static class RequestAvailability
{
    public static bool IsOpen(MediaRequestStatus status) =>
        status is MediaRequestStatus.Pending or MediaRequestStatus.Approved or MediaRequestStatus.Sent;

    /// <summary>A movie is present in a quality when one of its versions has it.</summary>
    public static LocalPresence Movie(IEnumerable<VersionSize> versions, bool is4K)
    {
        ArgumentNullException.ThrowIfNull(versions);
        return versions.Any(v => v.Matches(is4K)) ? LocalPresence.Full : LocalPresence.None;
    }

    /// <summary>
    /// Discover card of a show (no TMDB episode data per card): full when the show has local episodes and every one has
    /// a version of the quality, partial when some have.
    /// </summary>
    public static LocalPresence ShowCard(IEnumerable<IReadOnlyCollection<VersionSize>> episodes, bool is4K)
    {
        ArgumentNullException.ThrowIfNull(episodes);
        var (total, matching) = (0, 0);
        foreach (var versions in episodes)
        {
            total++;
            if (versions.Any(v => v.Matches(is4K)))
                matching++;
        }
        return Of(total, matching);
    }

    /// <summary>
    /// A season in a quality: full when every aired episode has a local version of it. A season without aired episodes
    /// is never present.
    /// </summary>
    public static LocalPresence Season(IReadOnlyDictionary<int, IReadOnlyCollection<VersionSize>> localEpisodes, IReadOnlyCollection<int> airedEpisodes, bool is4K)
    {
        ArgumentNullException.ThrowIfNull(localEpisodes);
        ArgumentNullException.ThrowIfNull(airedEpisodes);
        var matching = airedEpisodes.Count(e => localEpisodes.TryGetValue(e, out var versions) && versions.Any(v => v.Matches(is4K)));
        return Of(airedEpisodes.Count, matching);
    }

    private static LocalPresence Of(int total, int matching) =>
        total == 0 || matching == 0 ? LocalPresence.None : matching == total ? LocalPresence.Full : LocalPresence.Partial;

    /// <summary>
    /// The state per quality. Present beats everything; then a download, then an open request or a held title (D148),
    /// then partial presence. A download belongs to the newest sent request on its entry, without one to the held title on
    /// it, so a shared instance (D145) never reports it for both qualities.
    /// </summary>
    public static Availability Of(
        LocalPresence standard, LocalPresence uhd, IReadOnlyCollection<OpenRequest> requests, IEnumerable<RequestDownload> downloads,
        IReadOnlyCollection<HeldTitle>? held = null)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(downloads);
        held ??= [];
        var progress = new Dictionary<bool, double>();
        foreach (var download in downloads)
        {
            var owner = requests.Where(r => r.Status == MediaRequestStatus.Sent && r.ServiceId == download.ServiceId && r.EntryKey == download.EntryKey)
                .MaxBy(r => r.CreatedAt);
            bool? quality = owner?.Is4K
                ?? held.FirstOrDefault(h => h.ServiceId == download.ServiceId && h.EntryKey == download.EntryKey)?.Is4K;
            if (quality is { } is4K)
                progress[is4K] = Math.Max(progress.GetValueOrDefault(is4K), download.Progress);
        }
        return new Availability(State(standard, false), State(uhd, true));

        QualityAvailability State(LocalPresence presence, bool is4K)
        {
            if (presence == LocalPresence.Full)
                return new QualityAvailability(QualityState.Available);
            if (progress.TryGetValue(is4K, out var p))
                return new QualityAvailability(QualityState.Downloading, Math.Round(Math.Clamp(p, 0, 1), 3));
            if (requests.Any(r => r.Is4K == is4K && IsOpen(r.Status)) || held.Any(h => h.Is4K == is4K))
                return new QualityAvailability(QualityState.Requested);
            return presence == LocalPresence.Partial ? new QualityAvailability(QualityState.Partial) : QualityAvailability.None;
        }
    }
}
