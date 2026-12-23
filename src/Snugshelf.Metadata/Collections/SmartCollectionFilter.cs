using System.Text.Json;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Problems;
using Snugshelf.Metadata.Items;

namespace Snugshelf.Metadata.Collections;

/// <summary>
/// Saved grid filter of a smart collection (D155 (k)), stored as <c>Collection.FilterJson</c> and evaluated at read time
/// with the grid query of the collection's library. Only filters that do not depend on the viewer: genre (name), years,
/// resolution, people with a role. Watched, favorites and the to-watch shelf stay out, because a shared collection and the
/// deletion rules (D155 (s)) see it without a user.
/// </summary>
public sealed record SmartCollectionFilter(
    string? Genre = null,
    int? YearFrom = null,
    int? YearTo = null,
    string? Resolution = null,
    IReadOnlyList<Guid>? PersonIds = null,
    string? Role = null)
{
    public const int MinYear = 1800;
    public const int MaxYear = 3000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Error text for an invalid filter, else <c>null</c> (400 <c>collection.filter_invalid</c>).</summary>
    public string? Validate() => Refusal()?.Message;

    /// <summary>The English error text and the server text of an invalid filter (D173), else <c>null</c>.</summary>
    public (string Message, ProblemText Text)? Refusal()
    {
        var genre = Genre?.Trim();
        if (genre is { Length: > Core.Entities.Genre.MaxNameLength })
            return ("genre is too long.", ProblemText.Of("problems.collection.filter_invalid.genre_length", ("max", Core.Entities.Genre.MaxNameLength)));
        if ((YearFrom is { } from && from is < MinYear or > MaxYear) || (YearTo is { } to && to is < MinYear or > MaxYear))
        {
            var message = YearFrom is < MinYear or > MaxYear
                ? $"yearFrom must lie between {MinYear} and {MaxYear}."
                : $"yearTo must lie between {MinYear} and {MaxYear}.";
            return (message, ProblemText.Of("problems.collection.filter_invalid.year_range", ("min", MinYear), ("max", MaxYear)));
        }
        if (YearFrom is { } a && YearTo is { } b && a > b)
            return ("yearFrom must not lie after yearTo.", ProblemText.Of("problems.collection.filter_invalid.year_order"));
        if (Resolution is { } resolution && !ItemResolutions.IsKnown(resolution))
            return ($"Unknown resolution '{resolution}' (sd, hd, uhd).", ProblemText.Of("problems.collection.filter_invalid.resolution"));
        if (Role is { } role && !PersonRoles.IsKnown(role))
            return ($"Unknown role '{role}' (cast, director).", ProblemText.Of("problems.collection.filter_invalid.role"));
        if (PersonIds is { Count: > ItemQueries.MaxPersonFilters })
            return ($"At most {ItemQueries.MaxPersonFilters} personIds.",
                ProblemText.Of("problems.collection.filter_invalid.people_count", ("max", ItemQueries.MaxPersonFilters)));
        if (string.IsNullOrEmpty(genre) && YearFrom is null && YearTo is null && Resolution is null && PersonIds is not { Count: > 0 })
            return ("A smart collection needs at least one filter (genre, years, resolution or people).", ProblemText.Of("problems.collection.filter_invalid.empty"));
        return null;
    }

    /// <summary>The stored form: trimmed genre, distinct people, no role without people.</summary>
    public SmartCollectionFilter Normalized()
    {
        var genre = string.IsNullOrWhiteSpace(Genre) ? null : Genre.Trim();
        var people = PersonIds is { Count: > 0 } ids ? ids.Distinct().ToList() : null;
        return new SmartCollectionFilter(genre, YearFrom, YearTo, Resolution, people, people is null ? null : Role);
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>The filter of <paramref name="json"/>, <c>null</c> when it is missing or unreadable.</summary>
    public static SmartCollectionFilter? Parse(string? json)
    {
        if (string.IsNullOrEmpty(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<SmartCollectionFilter>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Fits into <see cref="Collection.FilterJson"/>.</summary>
    public bool Fits() => ToJson().Length <= Collection.MaxFilterJsonLength;
}
