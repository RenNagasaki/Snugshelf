namespace Snugshelf.Core.Entities;

/// <summary>
/// One theme music variant of a movie or show (D125, D162): per source and language, at most one row with
/// <see cref="Language"/> <c>null</c> per source. <see cref="ThemeState.Local"/>: <see cref="Path"/> is the full path in
/// the media folder; <see cref="ThemeState.Downloaded"/> and <see cref="ThemeState.Missing"/>: a file name below
/// <c>{Paths:Cache}/themes</c>.
/// </summary>
public sealed class ItemTheme : Entity
{
    public const int MaxSourceNameLength = 200;

    public const string LocalSourceName = "local";

    public const string TvThemesSourceName = "snugshelf.video:tvthemes";

    /// <summary>The stored name while tvthemes was a built-in source; the next refresh of the item renames the row.</summary>
    public const string LegacyTvThemesSourceName = "snugshelf:tvthemes";

    public Guid ItemId { get; set; }

    /// <summary>ISO 639-1, <c>null</c> = language unknown.</summary>
    public string? Language { get; set; }

    public ThemeState State { get; set; }

    /// <summary><see cref="LocalSourceName"/>, <c>&lt;addonId&gt;:&lt;name&gt;</c> or <see cref="LegacyTvThemesSourceName"/>.</summary>
    public required string SourceName { get; set; }

    public required string Path { get; set; }

    public long? Size { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary><paramref name="sourceName"/> is tvthemes under its present or its earlier name.</summary>
    public static bool IsTvThemes(string sourceName) => sourceName is TvThemesSourceName or LegacyTvThemesSourceName;
}

/// <summary>State of a theme row (stored as text, D125).</summary>
public enum ThemeState
{
    Local,
    Downloaded,

    /// <summary>The download failed for this file name, retried only on an explicit refresh; never played.</summary>
    Missing,
}
