using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Core.Entities;
using Snugshelf.Metadata.Images;

namespace Snugshelf.Metadata.Providers;

/// <summary>
/// Converts between the contract's <see cref="MetadataResult"/> and the refresh's merge model <see cref="MetadataRecord"/>
/// (D169 (2)). <c>keyOwner</c> is the provider the person, photo, collection and image keys of a result belong to
/// (the provider itself; the built-in NFO provider names TMDB, whose ids its files carry).
/// </summary>
public static class MetadataResults
{
    public static MetadataResult ToResult(MetadataRecord record, string keyOwner)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(keyOwner);
        return new MetadataResult
        {
            Title = record.Title,
            OriginalTitle = record.OriginalTitle,
            SortTitle = record.SortTitle,
            Year = record.Year,
            ReleaseDate = record.ReleaseDate,
            Summary = record.Summary,
            Rating = record.Rating,
            ContentRating = record.ContentRating,
            Runtime = record.Runtime,
            Genres = [.. record.Genres],
            Tags = [.. record.Tags],
            Collection = record.CollectionName is { } name ? new MetadataCollection(name, record.CollectionKey) : null,
            Credits = [.. record.Credits.Select(c => new MetadataCredit(c.Name, CreditKindName(c.Kind), c.Role, c.Order, c.PersonKey,
                c.Photo is null ? null : ProviderImageKeys.KeyOf(keyOwner, c.Photo)))],
            ExternalIds = new Dictionary<string, string>(record.ExternalIds, StringComparer.Ordinal),
            Images = [.. record.Images.Select(ImageOf).OfType<MetadataImage>()],
            SeasonNumber = record.Season,
            EpisodeNumber = record.Episode,
            SeriesStatus = record.SeriesStatus switch
            {
                Core.Entities.SeriesStatus.Continuing => MetadataSeriesStatuses.Continuing,
                Core.Entities.SeriesStatus.Ended => MetadataSeriesStatuses.Ended,
                _ => null,
            },
            OriginalLanguage = record.OriginalLanguage,
        };
    }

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

    private static MetadataImage? ImageOf(ImageCandidate candidate)
    {
        var kind = candidate.Kind switch
        {
            ImageKind.Poster => MetadataImageKinds.Poster,
            ImageKind.Backdrop => MetadataImageKinds.Backdrop,
            ImageKind.Logo => MetadataImageKinds.Logo,
            _ => MetadataImageKinds.Thumb,
        };
        if (candidate.LocalPath is { } path)
            return Path.IsPathFullyQualified(path) ? new MetadataImage(kind, localPath: path) : null;
        if (candidate.Url is { IsAbsoluteUri: true } url && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps))
            return new MetadataImage(kind, url: url);
        return ProviderRules.IsValidImageKey(candidate.Key) ? new MetadataImage(kind, key: candidate.Key) : null;
    }

    private static ImageKind? ImageKindOf(string? kind) => kind switch
    {
        MetadataImageKinds.Poster => ImageKind.Poster,
        MetadataImageKinds.Backdrop => ImageKind.Backdrop,
        MetadataImageKinds.Logo => ImageKind.Logo,
        MetadataImageKinds.Thumb => ImageKind.Thumb,
        _ => null,
    };

    private static string CreditKindName(CreditKind kind) => kind switch
    {
        CreditKind.Director => MetadataCreditKinds.Director,
        CreditKind.Writer => MetadataCreditKinds.Writer,
        CreditKind.Producer => MetadataCreditKinds.Producer,
        _ => MetadataCreditKinds.Actor,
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
