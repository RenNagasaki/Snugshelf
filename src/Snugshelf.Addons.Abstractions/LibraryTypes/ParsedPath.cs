namespace Snugshelf.Addons.Abstractions.LibraryTypes;

/// <summary>
/// Where a file belongs (ADDONS.md 2.1 "item writer"): the levels from the top (a standalone title or a series) down to
/// the item that carries the file. The host's scanner writes the items; an addon never does. A chain other than one
/// <see cref="KindRole.Standalone"/> level or <see cref="KindRole.Series"/> &gt; <see cref="KindRole.SeriesGroup"/> &gt;
/// <see cref="KindRole.SeriesEntry"/> of the type's own kinds is a scan error for that file. Equal when every value
/// and every level is equal.
/// </summary>
public sealed record ParsedPath
{
    /// <param name="levels">From the top down, at least one.</param>
    /// <param name="anchorKey">
    /// Recognises the top-level item among its siblings of the same library folder independent of titles the metadata
    /// match changes later (for example the series folder). Same key = same top-level item.
    /// </param>
    /// <param name="versionName">The name of the media version from the file name, <c>null</c> for the default.</param>
    /// <param name="partNumber">Part of a multi-part version (1 or higher), <c>null</c> = the file is the whole version.</param>
    /// <param name="stackKey">With <paramref name="partNumber"/>: the same key below the same item = parts of one version.</param>
    public ParsedPath(IReadOnlyList<ParsedLevel> levels, string anchorKey, string? versionName = null, int? partNumber = null, string? stackKey = null)
    {
        ArgumentNullException.ThrowIfNull(levels);
        if (levels.Count == 0)
            throw new ArgumentException("A parse result has at least one level.", nameof(levels));
        if (levels.Any(l => l is null))
            throw new ArgumentException("A parse result has no null level.", nameof(levels));
        ArgumentException.ThrowIfNullOrEmpty(anchorKey);
        if (partNumber is < 1)
            throw new ArgumentOutOfRangeException(nameof(partNumber), partNumber, "A part number is 1 or higher.");
        Levels = [.. levels];
        AnchorKey = anchorKey;
        VersionName = versionName;
        PartNumber = partNumber;
        StackKey = stackKey;
    }

    public IReadOnlyList<ParsedLevel> Levels { get; }

    public string AnchorKey { get; }

    public string? VersionName { get; }

    public int? PartNumber { get; }

    public string? StackKey { get; }

    public bool Equals(ParsedPath? other) =>
        other is not null
        && Levels.SequenceEqual(other.Levels)
        && AnchorKey == other.AnchorKey
        && VersionName == other.VersionName
        && PartNumber == other.PartNumber
        && StackKey == other.StackKey;

    public override int GetHashCode() => HashCode.Combine(Levels.Count, Levels[0], AnchorKey, VersionName, PartNumber, StackKey);
}

/// <summary>
/// One level of a <see cref="ParsedPath"/> as the path names it. <see cref="Kind"/> is a kind of the parsing type;
/// <see cref="Title"/> is replaced by the metadata match later. Equal when every value, the external ids and the extra
/// values are equal.
/// </summary>
public sealed record ParsedLevel
{
    /// <param name="kind">A kind of the library type (<see cref="LibraryTypeRules.NamePattern"/>).</param>
    /// <param name="title">The title from the path.</param>
    /// <param name="year">The year from the path.</param>
    /// <param name="indexNumber">The number of a group in its series or of an entry in its group.</param>
    /// <param name="indexNumberEnd">The last number of an entry that spans several (a double episode).</param>
    /// <param name="parentIndexNumber">The group number of an entry.</param>
    /// <param name="externalIds">Ids from tags such as <c>{tmdb-12345}</c>, key = provider in lower case; hints for the match only.</param>
    /// <param name="extra">Type-specific integers for <c>Item.ExtraJson</c>.</param>
    public ParsedLevel(
        string kind,
        string title,
        int? year = null,
        int? indexNumber = null,
        int? indexNumberEnd = null,
        int? parentIndexNumber = null,
        IReadOnlyDictionary<string, string>? externalIds = null,
        IReadOnlyDictionary<string, int>? extra = null)
    {
        if (!LibraryTypeRules.IsValidName(kind))
            throw new ArgumentException($"Kind '{kind}' does not match {LibraryTypeRules.NamePattern}.", nameof(kind));
        ArgumentNullException.ThrowIfNull(title);
        Kind = kind;
        Title = title;
        Year = year;
        IndexNumber = indexNumber;
        IndexNumberEnd = indexNumberEnd;
        ParentIndexNumber = parentIndexNumber;
        ExternalIds = externalIds is null ? Empty<string>() : new Dictionary<string, string>(externalIds, StringComparer.Ordinal);
        Extra = extra is null ? Empty<int>() : new Dictionary<string, int>(extra, StringComparer.Ordinal);
    }

    public string Kind { get; }

    public string Title { get; }

    public int? Year { get; }

    public int? IndexNumber { get; }

    public int? IndexNumberEnd { get; }

    public int? ParentIndexNumber { get; }

    public IReadOnlyDictionary<string, string> ExternalIds { get; }

    public IReadOnlyDictionary<string, int> Extra { get; }

    public bool Equals(ParsedLevel? other) =>
        other is not null
        && Kind == other.Kind
        && Title == other.Title
        && Year == other.Year
        && IndexNumber == other.IndexNumber
        && IndexNumberEnd == other.IndexNumberEnd
        && ParentIndexNumber == other.ParentIndexNumber
        && SameEntries(ExternalIds, other.ExternalIds)
        && SameEntries(Extra, other.Extra);

    public override int GetHashCode() => HashCode.Combine(Kind, Title, Year, IndexNumber, IndexNumberEnd, ParentIndexNumber, ExternalIds.Count, Extra.Count);

    private static Dictionary<string, T> Empty<T>() => new(StringComparer.Ordinal);

    private static bool SameEntries<T>(IReadOnlyDictionary<string, T> a, IReadOnlyDictionary<string, T> b) =>
        a.Count == b.Count && a.All(e => b.TryGetValue(e.Key, out var value) && EqualityComparer<T>.Default.Equals(e.Value, value));
}
