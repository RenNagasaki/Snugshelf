namespace Snugshelf.Metadata.Surprise;

/// <summary>
/// Runtime rule of "Ueberrasch mich" (D155): a movie's runtime is <c>Item.Runtime</c>, else its longest version (the card
/// rule, D81); a show's episode runtime is the lower median of its visible episodes with a known runtime, so a single
/// double-length finale or a short special does not decide. A title without a known runtime never fits a limit.
/// </summary>
public static class SurpriseRuntimes
{
    /// <summary>Lower median of <paramref name="episodes"/>, <c>null</c> when there is none.</summary>
    public static TimeSpan? EpisodeRuntime(IEnumerable<TimeSpan> episodes)
    {
        ArgumentNullException.ThrowIfNull(episodes);
        var sorted = episodes.Order().ToList();
        return sorted.Count == 0 ? null : sorted[(sorted.Count - 1) / 2];
    }

    /// <summary>Own runtime, else the longest of <paramref name="versions"/>.</summary>
    public static TimeSpan? Effective(TimeSpan? own, IEnumerable<TimeSpan> versions)
    {
        ArgumentNullException.ThrowIfNull(versions);
        if (own is not null)
            return own;
        TimeSpan? longest = null;
        foreach (var version in versions)
        {
            if (longest is null || version > longest)
                longest = version;
        }
        return longest;
    }

    public static bool Fits(TimeSpan? runtime, TimeSpan max) => runtime is { } value && value <= max;
}
