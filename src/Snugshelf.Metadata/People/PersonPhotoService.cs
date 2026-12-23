using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Metadata.Http;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Providers.Tmdb;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.Metadata.People;

/// <summary>
/// <c>GET /people/{id}/photo</c> (D162): the person's photo from the image cache, signed over <c>person-photo:{id}</c> in the
/// image window. Visible with a credit of any kind on an item the token's user sees (admins: every person). A photo whose
/// file is missing (never prefetched, guest star, restore with an empty cache) is downloaded once from the provider in
/// <c>Person.ProviderId</c> (D169 (13); a row without one holds a TMDB path): one download per photo at a time, at most
/// <see cref="MaxLazyDownloads"/> at once, a failure answers 502 for <see cref="FailureFor"/> without asking the provider
/// again. The row is updated only while its <c>ProfilePath</c> is unchanged.
/// </summary>
public sealed partial class PersonPhotoService(
    IDbContextFactory<SnugshelfDbContext> contexts, IMediaUrlSigner signer, ImageStore store, PersonPhotoFiles files,
    IItemVisibilityCache visibility, TimeProvider time, ILogger<PersonPhotoService> logger) : IDisposable
{
    public const int MaxLazyDownloads = 4;

    public static readonly TimeSpan FailureFor = TimeSpan.FromMinutes(10);

    private const int MaxFailuresKept = 10_000;

    private readonly SemaphoreSlim _downloads = new(MaxLazyDownloads);
    private readonly ConcurrentDictionary<string, Lazy<Task<StoredImage?>>> _inFlight = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _failedUntil = new(StringComparer.Ordinal);

    public static string Reference(Guid personId) => "person-photo:" + personId.ToString("D");

    /// <summary>Relative URL (to <c>Http:BaseUrl</c>) of the photo, <c>null</c> when the person has none.</summary>
    public string? UrlFor(Guid userId, long tokenGeneration, Guid personId, string? providerId, string? profilePath, string? photoPath) =>
        PersonPhotoFiles.IsProfilePath(PhotoProvider(providerId), profilePath) || photoPath is not null
            ? $"api/v1/people/{personId}/photo?st={Uri.EscapeDataString(signer.SignProviderImage(userId, tokenGeneration, Reference(personId)))}"
            : null;

    public async Task<ImageResult> GetAsync(Guid personId, string? token, int? width, string? format, CancellationToken cancellationToken)
    {
        if (ImageRequests.Invalid(width, format, out var chosen) is { } invalid)
            return invalid;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var (user, failure) = await ImageRequests.UserAsync(db, signer, token,
            generation => signer.VerifyProviderImage(token, Reference(personId), generation), cancellationToken).ConfigureAwait(false);
        if (user is null)
            return failure!;
        var viewer = user.Role == UserRole.Admin ? ItemViewer.Admin(user.UserId) : await visibility.GetViewerAsync(user.UserId, cancellationToken).ConfigureAwait(false);
        if (viewer is null)
            return ImageRequests.Invalid();
        var person = await db.People.AsNoTracking().Where(p => p.Id == personId).Select(p => new { p.ProviderId, p.ProfilePath, p.PhotoPath, p.PhotoBlurHash })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (person is null || !await VisibleAsync(db, viewer, personId, cancellationToken).ConfigureAwait(false))
            return ImageResult.Fail(StatusCodes.Status404NotFound, PersonService.NotFoundCode, "Person not found.");

        string relative;
        var providerId = PhotoProvider(person.ProviderId);
        if (PersonPhotoFiles.IsProfilePath(providerId, person.ProfilePath))
        {
            var profilePath = person.ProfilePath!;
            var known = person.PhotoPath == ImageStore.PersonPhotoPathFor(providerId, profilePath) ? person.PhotoBlurHash : null;
            var stored = await files.CachedAsync(providerId, profilePath, known, cancellationToken).ConfigureAwait(false)
                ?? (FailedRecently(providerId, profilePath) ? null : await DownloadOnceAsync(providerId, profilePath).ConfigureAwait(false));
            if (stored is null)
                return ImageResult.Fail(StatusCodes.Status502BadGateway, MetadataRefreshJobHandler.ProviderUnavailableNotice, $"{providerId} did not deliver the photo.",
                    ProblemText.Of("problems.metadata.provider_unavailable.discover_person_photo", ("provider", providerId)));
            if (stored.Path != person.PhotoPath || stored.BlurHash != person.PhotoBlurHash)
            {
                await db.People.Where(p => p.Id == personId && p.ProfilePath == profilePath).ExecuteUpdateAsync(u => u
                    .SetProperty(p => p.PhotoPath, stored.Path)
                    .SetProperty(p => p.PhotoBlurHash, stored.BlurHash), cancellationToken).ConfigureAwait(false);
            }
            relative = stored.Path;
        }
        else if (person.PhotoPath is { } existing && store.Exists(existing))
        {
            relative = existing;
        }
        else
        {
            return NoPhoto();
        }

        var normalized = ImageStore.NormalizeWidth(width);
        var file = await store.GetSizedAsync(relative, normalized, chosen, cancellationToken).ConfigureAwait(false);
        if (file is null)
            return NoPhoto();
        var etag = $"\"{personId:N}-{Path.GetFileName(relative)}-{normalized}-{chosen.ToString().ToLowerInvariant()}\"";
        return new ImageResult(new ImageFile(file, ImageRequests.ContentType(chosen), etag, user.ExpiresAt), StatusCodes.Status200OK);
    }

    private static ImageResult NoPhoto() =>
        ImageResult.Fail(StatusCodes.Status404NotFound, ImageService.NotFoundCode, "The person has no photo.", ProblemText.Of("problems.image.not_found.discover_no_photo"));

    public void Dispose() => _downloads.Dispose();

    private static string PhotoProvider(string? providerId) => providerId ?? TmdbIds.ProviderId;

    private static string FlightKey(string providerId, string profilePath) => ImageStore.PersonPhotoPathFor(providerId, profilePath);

    /// <summary>A credit of any kind on an item the viewer sees; admins see every person.</summary>
    private static async Task<bool> VisibleAsync(SnugshelfDbContext db, ItemViewer viewer, Guid personId, CancellationToken cancellationToken) =>
        viewer.IsAdmin
        || await db.Credits.Where(c => c.PersonId == personId)
            .Join(db.VisibleItemsFor(viewer), c => c.ItemId, i => i.Id, (c, _) => c.Id)
            .AnyAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>Requests for the same photo share one download; it is not bound to a single request's cancellation.</summary>
    private async Task<StoredImage?> DownloadOnceAsync(string providerId, string profilePath)
    {
        var key = FlightKey(providerId, profilePath);
        var flight = _inFlight.GetOrAdd(key, _ => new Lazy<Task<StoredImage?>>(() => DownloadAsync(providerId, profilePath)));
        try
        {
            return await flight.Value.ConfigureAwait(false);
        }
        finally
        {
            _inFlight.TryRemove(new KeyValuePair<string, Lazy<Task<StoredImage?>>>(key, flight));
        }
    }

    private async Task<StoredImage?> DownloadAsync(string providerId, string profilePath)
    {
        await _downloads.WaitAsync().ConfigureAwait(false);
        try
        {
            // A flight that started after another one finished finds its file or its failure.
            if (await files.CachedAsync(providerId, profilePath, null, CancellationToken.None).ConfigureAwait(false) is { } cached)
                return cached;
            if (FailedRecently(providerId, profilePath))
                return null;
            StoredImage? stored;
            try
            {
                stored = await files.DownloadAsync(providerId, profilePath, CancellationToken.None).ConfigureAwait(false);
            }
            catch (DownloadRejectedException e)
            {
                LogDownloadFailed(logger, profilePath, providerId, e.Reason);
                stored = null;
            }
            if (stored is null)
                RememberFailure(providerId, profilePath);
            return stored;
        }
        finally
        {
            _downloads.Release();
        }
    }

    private bool FailedRecently(string providerId, string profilePath) =>
        _failedUntil.TryGetValue(FlightKey(providerId, profilePath), out var until) && until > time.GetUtcNow();

    private void RememberFailure(string providerId, string profilePath)
    {
        var now = time.GetUtcNow();
        if (_failedUntil.Count >= MaxFailuresKept)
        {
            foreach (var (path, until) in _failedUntil)
            {
                if (until <= now)
                    _failedUntil.TryRemove(new KeyValuePair<string, DateTimeOffset>(path, until));
            }
            if (_failedUntil.Count >= MaxFailuresKept)
                _failedUntil.Clear();
        }
        _failedUntil[FlightKey(providerId, profilePath)] = now + FailureFor;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Photo {ProfilePath} not downloaded from {ProviderId}: {Reason}")]
    private static partial void LogDownloadFailed(ILogger logger, string profilePath, string providerId, string reason);
}
