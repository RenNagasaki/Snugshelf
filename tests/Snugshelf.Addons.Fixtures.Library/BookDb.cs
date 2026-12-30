using System.Text;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Fixtures.Library;

/// <summary>
/// The deterministic in-memory data of the provider <c>bookdb</c> (contract 1.4.0): two book series, a booklet, the person
/// <c>p1</c> with a photo who wrote both series, the collection <c>road-cycle</c>, the list <c>new-books</c>, and S1E1 of
/// <see cref="AiringKey"/> aired on the last day of every air check window.
/// </summary>
public static class BookDb
{
    public const string ProviderId = "bookdb";
    public const string VolumeOrdering = "volume";
    public const string NewBooks = "new-books";
    public const string Size = "normal";
    public const string PersonKey = "p1";
    public const string PersonPhoto = "p1.png";
    public const string SvgKey = "vector.svg";
    public const string AiringKey = "long-road";

    /// <summary>A 1x1 PNG, the bytes of every known image key except <see cref="SvgKey"/>.</summary>
    public static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");

    public static readonly byte[] Svg = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"1\" height=\"1\"/>");

    public static IReadOnlyList<Title> Titles { get; } =
    [
        new("long-road", BooksKinds.Series, CatalogueContentKinds.Series, "The Long Road", 2001, "A road that does not end.", "road-cycle", 2),
        new("harbour", BooksKinds.Series, CatalogueContentKinds.Series, "Harbour Tales", 1999, "Stories from the harbour.", null, 1),
        new("pocket-guide", BooksKinds.Booklet, CatalogueContentKinds.Movie, "Pocket Guide", 2010, "A guide for the pocket.", null, 0),
    ];

    public static Title? Find(string? key) => Titles.FirstOrDefault(t => t.Key == key);

    public static Title? FindByName(string? name) => Titles.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

    public static CatalogueTitle Catalogue(Title title) =>
        new(title.Key, title.ContentKind, title.Name, title.Year, title.Summary, title.Key + ".png", 80);

    public static IReadOnlyList<Title> TitlesOf(string personKey) => personKey == PersonKey ? [.. Titles.Where(t => t.ContentKind == CatalogueContentKinds.Series)] : [];

    /// <summary>A title: <see cref="Volumes"/> volumes of two books each for a series.</summary>
    public sealed record Title(string Key, string Kind, string ContentKind, string Name, int Year, string Summary, string? Collection, int Volumes);
}

/// <summary>The images of <c>bookdb</c>: one size, the PNG for every known key, SVG bytes for <see cref="BookDb.SvgKey"/>.</summary>
public sealed class BookDbImages : IProviderImages
{
    public IReadOnlyList<string> Sizes { get; } = [BookDb.Size];

    public Task<byte[]?> GetAsync(string key, string size, CancellationToken cancellationToken)
    {
        if (key == BookDb.SvgKey)
            return Task.FromResult<byte[]?>(BookDb.Svg);
        var known = key == BookDb.PersonPhoto || BookDb.Titles.Any(t => key == t.Key + ".png");
        return Task.FromResult(known ? BookDb.Png : null);
    }
}

/// <summary>The metadata provider <c>bookdb</c>: every kind of <c>books</c>, ordering <c>volume</c>, search by title.</summary>
public sealed class BookDbMetadataProvider : IMetadataProvider
{
    public IReadOnlyList<string> Kinds { get; } = [BooksKinds.Series, BooksKinds.Volume, BooksKinds.Book, BooksKinds.Booklet];

    public IReadOnlyList<string> IdentityKeys { get; } = [BookDb.ProviderId];

    public IReadOnlyList<MetadataOrdering> Orderings { get; } = [new(BookDb.VolumeOrdering, BookDb.VolumeOrdering)];

    public bool SupportsSearch => true;

    public IProviderImages? Images { get; } = new BookDbImages();

    public bool IsValidId(string key, string value) => key == BookDb.ProviderId && BookDb.Find(value) is not null;

    public Task<MetadataMatch?> MatchAsync(MetadataQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.KnownIds.TryGetValue(BookDb.ProviderId, out var known) && BookDb.Find(known) is { } byId)
            return Task.FromResult<MetadataMatch?>(new MetadataMatch(byId.Key, false));
        return Task.FromResult(BookDb.FindByName(query.Title) is { } byName && byName.Kind == query.Kind
            ? new MetadataMatch(byName.Key, true)
            : null);
    }

    public Task<MetadataResult?> GetAsync(MetadataQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (BookDb.Find(query.OwnKey) is not { } title)
            return Task.FromResult<MetadataResult?>(null);
        return Task.FromResult<MetadataResult?>(new MetadataResult
        {
            Title = title.Name,
            Year = title.Year,
            Summary = title.Summary,
            Genres = ["Fiction"],
            Collection = title.Collection is { } collection ? new MetadataCollection("Road Cycle", collection) : null,
            Credits = title.ContentKind == CatalogueContentKinds.Series
                ? [new MetadataCredit("Ada Writer", MetadataCreditKinds.Writer, null, 0, BookDb.PersonKey, BookDb.PersonPhoto)]
                : [],
            ExternalIds = new Dictionary<string, string> { [BookDb.ProviderId] = title.Key },
            Images = [new MetadataImage(MetadataImageKinds.Poster, key: title.Key + ".png")],
        });
    }

    public Task<MetadataSeason?> GetSeasonAsync(MetadataSeasonQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Ordering != BookDb.VolumeOrdering || BookDb.Find(query.SeriesKey) is not { } title || query.SeasonNumber < 1 || query.SeasonNumber > title.Volumes)
            return Task.FromResult<MetadataSeason?>(null);
        var volume = query.SeasonNumber;
        return Task.FromResult<MetadataSeason?>(new MetadataSeason(
            new MetadataResult { Title = $"Volume {volume}" },
            [.. Enumerable.Range(1, 2).Select(n => new MetadataEpisode(volume, n, new MetadataResult { Title = $"{title.Name} {volume}.{n}" }))]));
    }

    public Task<IReadOnlyList<MetadataCandidate>> SearchAsync(MetadataSearch search, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(search);
        return Task.FromResult<IReadOnlyList<MetadataCandidate>>(
        [
            .. BookDb.Titles.Where(t => t.Kind == search.Kind && t.Name.Contains(search.Text, StringComparison.OrdinalIgnoreCase))
                .Take(search.Limit).Select(t => new MetadataCandidate(t.Key, t.Name, null, t.Year, t.Summary, t.Key + ".png")),
        ]);
    }
}

/// <summary>The last list query <c>bookdb</c> got, reported by <c>GET list-query</c>.</summary>
public sealed class BookDbListCalls
{
    private volatile string? _timeZone;

    public string? TimeZone { get => _timeZone; set => _timeZone = value; }
}

/// <summary>The catalogue provider <c>bookdb</c>: the list <c>new-books</c> in Discover and the library, person <c>p1</c>.</summary>
public sealed class BookDbCatalogueProvider(BookDbListCalls calls) : ICatalogueProvider
{
    public IReadOnlyList<CatalogueList> Lists { get; } =
        [new(BookDb.NewBooks, BookDb.NewBooks, CatalogueContentKinds.Series, [CataloguePlaces.Discover, CataloguePlaces.Library])];

    public IProviderImages? Images { get; } = new BookDbImages();

    public bool IsValidKey(string key) => key is { Length: > 0 and <= 64 } && key.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    public Task<CataloguePage?> ListAsync(CatalogueListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        calls.TimeZone = query.TimeZone;
        if (query.ListKey != BookDb.NewBooks)
            return Task.FromResult<CataloguePage?>(null);
        IReadOnlyList<CatalogueTitle> titles = query.Page == 1
            ? [.. BookDb.Titles.Where(t => t.ContentKind == CatalogueContentKinds.Series).Select(BookDb.Catalogue)]
            : [];
        return Task.FromResult<CataloguePage?>(new CataloguePage(titles, query.Page, 1));
    }

    public Task<CatalogueTitleInfo?> GetTitleAsync(CatalogueTitleQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return Task.FromResult(BookDb.Find(query.Key) is { } title
            ? new CatalogueTitleInfo
            {
                Title = BookDb.Catalogue(title),
                Seasons = [.. Enumerable.Range(1, title.Volumes).Select(n => new CatalogueSeason(n, $"Volume {n}", 2, null))],
            }
            : null);
    }

    public Task<CatalogueTitleDetails?> GetTitleDetailsAsync(CatalogueDetailsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return Task.FromResult(BookDb.Find(query.Key) is { } title
            ? new CatalogueTitleDetails
            {
                Title = BookDb.Catalogue(title),
                Genres = ["Fiction"],
                Posters = [new CatalogueImage(title.Key + ".png", 1, 1)],
                Crew = title.ContentKind == CatalogueContentKinds.Series
                    ? [new CatalogueCredit(BookDb.PersonKey, "Ada Writer", MetadataCreditKinds.Writer, null, BookDb.PersonPhoto)]
                    : [],
            }
            : null);
    }

    public Task<CataloguePerson?> GetPersonAsync(string personKey, string language, CancellationToken cancellationToken) =>
        Task.FromResult(personKey == BookDb.PersonKey
            ? new CataloguePerson { Key = BookDb.PersonKey, Biography = "Writes long books.", PhotoKey = BookDb.PersonPhoto, KnownFor = "Writing" }
            : null);

    public Task<IReadOnlyList<CatalogueTitle>?> GetPersonTitlesAsync(string personKey, string language, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CatalogueTitle>?>(personKey == BookDb.PersonKey ? [.. BookDb.TitlesOf(personKey).Select(BookDb.Catalogue)] : null);

    public Task<IReadOnlyList<string>?> GetSimilarAsync(CatalogueTitleQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return Task.FromResult<IReadOnlyList<string>?>(BookDb.Find(query.Key) is { } title
            ? [.. BookDb.Titles.Where(t => t.Key != title.Key && t.ContentKind == title.ContentKind).Select(t => t.Key)]
            : null);
    }

    public Task<IReadOnlyList<CatalogueAiredEpisode>?> GetAiredEpisodesAsync(CatalogueAiredQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return Task.FromResult<IReadOnlyList<CatalogueAiredEpisode>?>(BookDb.Find(query.Key) switch
        {
            null => null,
            { Key: BookDb.AiringKey } => [new CatalogueAiredEpisode(1, 1, query.To)],
            _ => [],
        });
    }

    public Task<CatalogueTitle?> SearchExactAsync(CatalogueExactSearch search, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(search);
        return Task.FromResult(BookDb.FindByName(search.Title) is { } title && title.Year == search.Year && title.ContentKind == search.ContentKind
            ? BookDb.Catalogue(title)
            : null);
    }
}
