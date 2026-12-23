using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Metadata;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.Search;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.Metadata.People;

/// <summary>Ein Treffer der Personensuche (D124). <see cref="ItemCount"/>: sichtbare Filme und Serien mit einer Rolle der Person.</summary>
public sealed record PersonHit(Guid Id, string Name, string? PhotoUrl, int ItemCount);

/// <summary>
/// Seite einer Person (D124, D149): sichtbare Filme und Serien mit einem Credit als Darsteller, Regie oder Buch, neueste zuerst. Biografie und Lebensdaten vom
/// Katalog-Anbieter der Person (D127), leer ohne aktiven Anbieter oder ohne Angaben dort. <see cref="KnownFor"/> roh vom Anbieter (<c>Acting</c>, <c>Directing</c>, …).
/// </summary>
public sealed record PersonView(
    Guid Id, string Name, string? PhotoUrl, IReadOnlyList<ItemCard> Items,
    string? Biography = null, DateOnly? BirthDate = null, DateOnly? DeathDate = null, string? BirthPlace = null, string? KnownFor = null);

/// <summary>
/// Personen in Suche und Personenseite (D124, D149). Die Suche zählt nur Rollen (<see cref="CreditKind.Actor"/>), die Seite
/// auch Regie und Buch, jeweils an Items, die der Aufrufer über <c>VisibleItemsFor</c> sieht; ein Credit in einer Episode zählt
/// für ihre Serie, wenn er die Serie sieht. Personen, die Discover gesehen hat (<c>CatalogueSeenAt</c>), haben eine Seite auch ohne Item.
/// Namen passen, wenn jedes Suchwort (<see cref="SearchTerms.Split"/>) ein Wort des Namens beginnt (<c>Person.SearchKey</c>).
/// </summary>
public sealed partial class PersonService(
    IDbContextFactory<SnugshelfDbContext> contexts, ItemService items, CandidatePosters posters, PersonPhotoService photos, CatalogueAccess catalogue,
    DiscoverService discover, IItemKinds itemKinds,
    TimeProvider time, ILogger<PersonService> logger)
{
    /// <summary>So lange gelten Biografie und Lebensdaten, danach fragt die nächste Personenseite TMDB erneut (D127).</summary>
    public static readonly TimeSpan DetailsFor = TimeSpan.FromDays(30);

    /// <summary>Höchstens so lange wartet die Personenseite auf TMDB, danach zeigt sie den gespeicherten Stand.</summary>
    public static readonly TimeSpan DetailsTimeout = TimeSpan.FromSeconds(5);

    public const string NotFoundCode = "person.not_found";

    /// <summary>Catalogue titles of a person stay this long in memory, for at most <see cref="MaxTitlesCached"/> people.</summary>
    public static readonly TimeSpan TitlesFor = TimeSpan.FromMinutes(30);

    private const int MaxTitlesCached = 300;

    private const int IdChunk = 500;

    private static readonly CreditKind[] SearchKinds = [CreditKind.Actor];

    private static readonly CreditKind[] PageKinds = [CreditKind.Actor, CreditKind.Director, CreditKind.Writer];

    private readonly ConcurrentDictionary<(string Provider, string Key, string Language), (IReadOnlyList<DiscoverFound> Titles, DateTimeOffset ExpiresAt)> _titles = new();

    public async Task<IReadOnlyList<PersonHit>> SearchAsync(ItemViewer viewer, string query, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var terms = SearchTerms.Split(query);
        if (terms.Count == 0)
            return [];
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var people = db.People.AsNoTracking();
        foreach (var term in terms)
        {
            var pattern = " " + term;
            people = people.Where(p => p.SearchKey.Contains(pattern));
        }
        var acting = await CreditedAsync(db, viewer, people.Select(p => p.Id), SearchKinds, cancellationToken).ConfigureAwait(false);
        var counts = acting.GroupBy(a => a.PersonId).ToDictionary(g => g.Key, g => g.Count());
        if (counts.Count == 0)
            return [];
        var ids = counts.Keys.ToList();
        var found = new List<Person>();
        foreach (var chunk in ids.Chunk(IdChunk))
            found.AddRange(await db.People.AsNoTracking().Where(p => chunk.Contains(p.Id)).ToListAsync(cancellationToken).ConfigureAwait(false));
        var generation = await TokenGenerations.OfAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);
        return [.. found.OrderByDescending(p => counts[p.Id]).ThenBy(p => p.SearchKey, StringComparer.Ordinal).ThenBy(p => p.Id).Take(limit)
            .Select(p => new PersonHit(p.Id, p.Name, photos.UrlFor(viewer.UserId, generation, p.Id, p.ProviderId, p.ProfilePath, p.PhotoPath), counts[p.Id]))];
    }

    public async Task<ItemResult<PersonView>> GetAsync(ItemViewer viewer, Guid personId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await FindAsync(db, viewer, personId, cancellationToken).ConfigureAwait(false) is not { } found)
            return NotFound<PersonView>();
        var (person, sorted) = found;
        var cards = await items.CardsAsync(viewer, sorted, cancellationToken).ConfigureAwait(false);
        if (cards.Count == 0 && !IsDiscoverPerson(person))
            return NotFound<PersonView>();
        var generation = await TokenGenerations.OfAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);
        person = await WithDetailsAsync(db, person, await catalogue.SnapshotAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        return new ItemResult<PersonView>(
            new PersonView(person.Id, person.Name, PhotoUrl(viewer, generation, person, cards.Count > 0), cards,
                person.Biography, person.BirthDate, person.DeathDate, person.BirthPlace, person.KnownFor), StatusCodes.Status200OK);
    }

    /// <summary>
    /// <c>GET /people/{id}/titles</c> (D149): the catalogue titles of the person from the provider of
    /// <see cref="Person.ProviderId"/> as Discover entries, cached for <see cref="TitlesFor"/> per provider, key and language.
    /// Not found by the rule of <see cref="GetAsync"/>; 409 <c>feature.unavailable</c> without any active catalogue provider;
    /// empty without a person key or when the person's provider is not active.
    /// </summary>
    public async Task<ItemResult<IReadOnlyList<DiscoverEntry>>> TitlesAsync(ItemViewer viewer, Guid personId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        Person person;
        string language;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await FindAsync(db, viewer, personId, cancellationToken).ConfigureAwait(false) is not { } found)
                return NotFound<IReadOnlyList<DiscoverEntry>>();
            person = found.Person;
            language = MetadataLanguages.Resolve(null, await LibrarySettingKeys.ServerLanguageAsync(db, cancellationToken).ConfigureAwait(false));
        }
        var snapshot = await catalogue.SnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (!catalogue.Registry.AnyActive(snapshot))
            return Fail(CatalogueAccess.FeatureOff);
        if (person.ProviderId is not { } providerId || person.ProviderKey is not { } personKey
            || catalogue.ActiveProvider(snapshot, providerId) is not { } provider)
            return new ItemResult<IReadOnlyList<DiscoverEntry>>([], StatusCodes.Status200OK);
        var key = (providerId, personKey, language);
        var now = time.GetUtcNow();
        IReadOnlyList<DiscoverFound> titles;
        if (_titles.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
        {
            titles = cached.Titles;
        }
        else
        {
            try
            {
                titles = [.. (await provider.GetPersonTitlesAsync(personKey, language, cancellationToken).ConfigureAwait(false) ?? [])
                    .Select(t => DiscoverFound.Of(providerId, t)).OfType<DiscoverFound>()];
            }
            catch (ProviderUnavailableException)
            {
                return Fail(CatalogueAccess.Unavailable);
            }
            if (_titles.Count >= MaxTitlesCached)
                _titles.Clear();
            _titles[key] = (titles, now + TitlesFor);
        }
        var entries = await discover.AnnotateAsync(viewer, titles, cancellationToken).ConfigureAwait(false);
        return new ItemResult<IReadOnlyList<DiscoverEntry>>(entries, StatusCodes.Status200OK);

        static ItemResult<IReadOnlyList<DiscoverEntry>> Fail(CatalogueRefusal refusal) =>
            ItemResult<IReadOnlyList<DiscoverEntry>>.Fail(refusal.Status, refusal.Code, refusal.Message, refusal.Text);
    }

    /// <summary>
    /// The person with the visible movies and shows of their acting, directing and writing credits, newest year first (no year
    /// last), then sort title; <c>null</c> when unknown or without such an item, unless Discover has seen the catalogue person (D149).
    /// </summary>
    private async Task<(Person Person, List<Guid> ItemIds)?> FindAsync(
        SnugshelfDbContext db, ItemViewer viewer, Guid personId, CancellationToken cancellationToken)
    {
        var person = await db.People.AsNoTracking().SingleOrDefaultAsync(p => p.Id == personId, cancellationToken).ConfigureAwait(false);
        if (person is null)
            return null;
        var topIds = (await CreditedAsync(db, viewer, db.People.Where(p => p.Id == personId).Select(p => p.Id), PageKinds, cancellationToken)
                .ConfigureAwait(false))
            .Select(a => a.TopId).Distinct().ToList();
        var order = new List<(Guid Id, int? Year, string SortKey)>();
        foreach (var chunk in topIds.Chunk(IdChunk))
        {
            order.AddRange((await db.VisibleItemsFor(viewer).Where(i => chunk.Contains(i.Id)).Select(i => new { i.Id, i.Year, i.SortKey })
                .ToListAsync(cancellationToken).ConfigureAwait(false)).Select(i => (i.Id, i.Year, i.SortKey)));
        }
        if (order.Count == 0 && !IsDiscoverPerson(person))
            return null;
        return (person, order.OrderBy(i => i.Year is null).ThenByDescending(i => i.Year).ThenBy(i => i.SortKey, StringComparer.Ordinal).ThenBy(i => i.Id)
            .Select(i => i.Id).ToList());
    }

    /// <summary>The library photo with a visible credit (D162), else the provider pass-through of a Discover-only person (D149).</summary>
    private string? PhotoUrl(ItemViewer viewer, long generation, Person person, bool credited) =>
        credited
            ? photos.UrlFor(viewer.UserId, generation, person.Id, person.ProviderId, person.ProfilePath, person.PhotoPath)
            : person.ProviderId is { } providerId ? posters.ProfileUrlFor(viewer.UserId, generation, providerId, person.ProfilePath) : null;

    private static bool IsDiscoverPerson(Person person) => person.ProviderKey is not null && person.CatalogueSeenAt is not null;

    private static ItemResult<T> NotFound<T>() => ItemResult<T>.Fail(StatusCodes.Status404NotFound, NotFoundCode, "Person not found.");

    /// <summary>
    /// Je Person die sichtbaren Filme und Serien mit einem Credit einer der <paramref name="kinds"/> (ohne Doppel). Credits an
    /// Episoden zählen für die Serie über die Staffel, beide müssen sichtbar sein.
    /// </summary>
    private async Task<List<(Guid PersonId, Guid TopId)>> CreditedAsync(
        SnugshelfDbContext db, ItemViewer viewer, IQueryable<Guid> personIds, CreditKind[] kinds, CancellationToken cancellationToken)
    {
        var visible = db.VisibleItemsFor(viewer);
        var titles = itemKinds.ListedTopLevel();
        var entries = itemKinds.WithRole(ItemKindRole.SeriesEntry);
        var groups = itemKinds.WithRole(ItemKindRole.SeriesGroup);
        var series = itemKinds.WithRole(ItemKindRole.Series);
        var rows = await (from c in db.Credits
                          where kinds.Contains(c.Kind) && personIds.Contains(c.PersonId)
                          join i in visible on c.ItemId equals i.Id
                          where titles.Contains(i.Kind) || entries.Contains(i.Kind)
                          select new { c.PersonId, i.Id, i.Kind, i.ParentId })
            .Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        var seasonIds = rows.Where(r => entries.Contains(r.Kind) && r.ParentId is not null).Select(r => r.ParentId!.Value).Distinct().ToList();
        var showOfSeason = new Dictionary<Guid, Guid>();
        foreach (var chunk in seasonIds.Chunk(IdChunk))
        {
            foreach (var season in await visible.Where(i => chunk.Contains(i.Id) && groups.Contains(i.Kind) && i.ParentId != null)
                         .Select(i => new { i.Id, i.ParentId }).ToListAsync(cancellationToken).ConfigureAwait(false))
                showOfSeason[season.Id] = season.ParentId!.Value;
        }
        var showIds = showOfSeason.Values.Distinct().ToList();
        var visibleShows = new HashSet<Guid>();
        foreach (var chunk in showIds.Chunk(IdChunk))
        {
            visibleShows.UnionWith(await visible.Where(i => chunk.Contains(i.Id) && series.Contains(i.Kind)).Select(i => i.Id)
                .ToListAsync(cancellationToken).ConfigureAwait(false));
        }
        var result = new HashSet<(Guid, Guid)>();
        foreach (var row in rows)
        {
            if (!entries.Contains(row.Kind))
                result.Add((row.PersonId, row.Id));
            else if (row.ParentId is { } seasonId && showOfSeason.TryGetValue(seasonId, out var showId) && visibleShows.Contains(showId))
                result.Add((row.PersonId, showId));
        }
        return [.. result];
    }

    /// <summary>
    /// Biografie und Lebensdaten frisch halten (D127): vom aktiven Katalog-Anbieter der Person (<see cref="Person.ProviderId"/>),
    /// wenn nie geholt, älter als <see cref="DetailsFor"/> oder in einer anderen Sprache. Ist der Anbieter nicht aktiv, antwortet
    /// die Seite ohne diese Angaben und ohne Abruf (D169 (5)). Ohne Antwort (Ausfall, Zeitlimit) bleibt der gespeicherte Stand
    /// und der nächste Aufruf versucht es erneut. Kein Lock: zwei gleichzeitige Aufrufe schreiben dieselben Werte.
    /// </summary>
    private async Task<Person> WithDetailsAsync(SnugshelfDbContext db, Person person, ProviderSnapshot snapshot, CancellationToken cancellationToken)
    {
        if (person.ProviderId is not { } providerId || person.ProviderKey is not { } personKey
            || catalogue.ActiveProvider(snapshot, providerId) is not { } provider)
        {
            person.Biography = null;
            person.BirthDate = null;
            person.DeathDate = null;
            person.BirthPlace = null;
            person.KnownFor = null;
            return person;
        }
        var language = MetadataLanguages.Resolve(null, await LibrarySettingKeys.ServerLanguageAsync(db, cancellationToken).ConfigureAwait(false));
        var now = time.GetUtcNow();
        if (person.DetailsFetchedAt is { } fetched && now - fetched < DetailsFor && person.DetailsLanguage == language)
            return person;
        CataloguePerson? details;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeout.CancelAfter(DetailsTimeout);
            try
            {
                details = await provider.GetPersonAsync(personKey, language, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is ProviderUnavailableException || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                LogDetailsFailed(logger, person.Id, e.Message);
                return person;
            }
        }
        var biography = Clip(details?.Biography, Person.MaxBiographyLength);
        var place = Clip(details?.BirthPlace, Person.MaxPlaceLength);
        var knownFor = Clip(details?.KnownFor, Person.MaxDepartmentLength);
        await db.People.Where(p => p.Id == person.Id).ExecuteUpdateAsync(u => u
            .SetProperty(p => p.Biography, biography)
            .SetProperty(p => p.BirthDate, details == null ? null : details.BirthDate)
            .SetProperty(p => p.DeathDate, details == null ? null : details.DeathDate)
            .SetProperty(p => p.BirthPlace, place)
            .SetProperty(p => p.KnownFor, knownFor)
            .SetProperty(p => p.DetailsFetchedAt, now)
            .SetProperty(p => p.DetailsLanguage, language), cancellationToken).ConfigureAwait(false);
        person.Biography = biography;
        person.BirthDate = details?.BirthDate;
        person.DeathDate = details?.DeathDate;
        person.BirthPlace = place;
        person.KnownFor = knownFor;
        return person;

        static string? Clip(string? text, int max) => text is null ? null : text.Length <= max ? text : text[..max];
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Person details for {PersonId} not fetched from the catalogue: {Reason}")]
    private static partial void LogDetailsFailed(ILogger logger, Guid personId, string reason);

}
