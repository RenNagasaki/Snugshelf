using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Core.Entities;
using Snugshelf.Metadata.Images;

namespace Snugshelf.Metadata.Providers;

/// <summary>
/// Converts the contract's <see cref="MetadataResult"/> to the refresh's merge model <see cref="MetadataRecord"/>
/// (D169 (2)). <c>keyOwner</c> is the provider the person, photo, collection and image keys of a result belong to
/// (the provider itself unless it names another one: <c>nfo</c> names <c>tmdb</c>, whose ids its files carry).
/// </summary>
public static class MetadataResults
{
    /// <summary>
    /// The merge model of a provider result. Unknown image and credit kinds, invalid external ids and keys the provider
    /// cannot own are dropped; <paramref name="keyOwner"/> becomes the provider of credits, collections and image keys.
    /// </summary>
    public static MetadataRecord ToRecord(MetadataResult result, string keyOwner)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(keyOwner);
        var record = new MetadataRecord
        {
            Title = result.Title,
            OriginalTitle = result.OriginalTitle,
            SortTitle = result.SortTitle,
            Year = result.Year,
            ReleaseDate = result.ReleaseDate,
            Summary = result.Summary,
            Rating = result.Rating,
            ContentRating = result.ContentRating,
            Runtime = result.Runtime,
            CollectionName = result.Collection?.Name,
            CollectionKey = result.Collection?.Key,
            CollectionProvider = result.Collection?.Key is null ? null : keyOwner,
            Season = result.SeasonNumber,
            Episode = result.EpisodeNumber,
            SeriesStatus = result.SeriesStatus switch
            {
                MetadataSeriesStatuses.Continuing => Core.Entities.SeriesStatus.Continuing,
                MetadataSeriesStatuses.Ended => Core.Entities.SeriesStatus.Ended,
                _ => null,
            },
            OriginalLanguage = result.OriginalLanguage,
        };
        record.Genres.AddRange((result.Genres ?? []).OfType<string>());
        record.Tags.AddRange((result.Tags ?? []).OfType<string>());
        foreach (var credit in (result.Credits ?? []).OfType<MetadataCredit>())
        {
            if (string.IsNullOrWhiteSpace(credit.Name) || CreditKindOf(credit.Kind) is not { } kind)
                continue;
            var personKey = credit.PersonKey is { Length: > 0 and <= ExternalId.MaxValueLength } key ? key : null;
            var photo = personKey is null ? null : ProviderImageKeys.StoredOf(keyOwner, credit.PhotoKey);
            record.Credits.Add(new CreditRecord(credit.Name, kind, credit.Role, credit.Order, personKey, photo, personKey is null ? null : keyOwner));
        }
        foreach (var (key, value) in result.ExternalIds ?? new Dictionary<string, string>())
        {
            if (ProviderRules.IsValidKey(key) && ProviderRules.IsValidExternalId(value))
                record.ExternalIds.TryAdd(key, value);
        }
        foreach (var image in (result.Images ?? []).OfType<MetadataImage>())
        {
            if (ImageKindOf(image.Kind) is not { } kind)
                continue;
            record.Images.Add(image.LocalPath is { } path ? new ImageCandidate(kind, LocalPath: path)
                : image.Url is { } url ? new ImageCandidate(kind, url)
                : new ImageCandidate(kind, Provider: keyOwner, Key: image.Key));
        }
        return record;
    }

    private static ImageKind? ImageKindOf(string? kind) => kind switch
    {
        MetadataImageKinds.Poster => ImageKind.Poster,
        MetadataImageKinds.Backdrop => ImageKind.Backdrop,
        MetadataImageKinds.Logo => ImageKind.Logo,
        MetadataImageKinds.Thumb => ImageKind.Thumb,
        _ => null,
    };

    private static CreditKind? CreditKindOf(string? kind) => kind switch
    {
        MetadataCreditKinds.Actor => CreditKind.Actor,
        MetadataCreditKinds.Director => CreditKind.Director,
        MetadataCreditKinds.Writer => CreditKind.Writer,
        MetadataCreditKinds.Producer => CreditKind.Producer,
        _ => null,
    };
}
