using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Security;
using Snugshelf.Data;

namespace Snugshelf.Streaming.LiveTv.Schedule.Api;

/// <summary>
/// Channel logos on disk and their signed URLs (LIVE_TV "API", logo): <c>{Paths:Config}/channel-logos/{channelId}-{hash}.{ext}</c>
/// (channel id in <c>D</c> format, hash = lower-case SHA-256 hex, <c>png</c> or <c>webp</c>); an upload is written to
/// <c>{final}.{random}.tmp</c> first and moved into place. URLs are signed per viewer with
/// <see cref="IMediaUrlSigner.SignProviderImage"/> over <c>channel-logo:{channelId:N}:{hash}</c> (image window).
/// </summary>
public sealed class ChannelLogoFiles(SnugshelfSettings settings, IMediaUrlSigner signer, IDbContextFactory<SnugshelfDbContext> contexts)
{
    public const string TempSuffix = ".tmp";

    public const string FolderName = "channel-logos";

    private static readonly string[] Extensions = ["png", "webp"];

    public string Root => Path.Combine(settings.Paths.Config, FolderName);

    public string PathOf(Guid channelId, string hash, string extension) =>
        Path.Combine(Root, string.Create(CultureInfo.InvariantCulture, $"{channelId:D}-{hash}.{extension}"));

    public string NewTempPath(Guid channelId, string hash, string extension) =>
        PathOf(channelId, hash, extension) + "." + Guid.NewGuid().ToString("N") + TempSuffix;

    /// <summary>The stored file of a logo with its media type, null when none exists.</summary>
    public (string Path, string ContentType)? Find(Guid channelId, string hash)
    {
        foreach (var extension in Extensions)
        {
            var path = PathOf(channelId, hash, extension);
            if (File.Exists(path))
                return (path, extension == "png" ? LogoImage.Png : LogoImage.WebP);
        }
        return null;
    }

    /// <summary>Removes every stored file of the logo; never throws (an orphan is removed by housekeeping later).</summary>
    public void Delete(Guid channelId, string hash)
    {
        foreach (var extension in Extensions)
        {
            try
            {
                File.Delete(PathOf(channelId, hash, extension));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Relative URL (to <c>Http:BaseUrl</c>) of the logo, signed for <paramref name="userId"/>.</summary>
    public string UrlFor(Guid userId, long tokenGeneration, Guid channelId, string hash) =>
        string.Create(CultureInfo.InvariantCulture,
            $"api/v1/channels/{channelId}/logo?v={hash}&st={Uri.EscapeDataString(signer.SignProviderImage(userId, tokenGeneration, Reference(channelId, hash)))}");

    /// <summary>
    /// The user who signed <paramref name="token"/> for this logo, when the signature is valid and not expired, the user
    /// exists and is not disabled, and the generation is current; otherwise null (the route answers 404).
    /// </summary>
    public async Task<Guid?> SignerAsync(string? token, Guid channelId, string? hash, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(hash) || signer.ReadImageToken(token) is not { } info)
            return null;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.AsNoTracking().Where(u => u.Id == info.UserId && !u.IsSystem)
            .Select(u => new { u.TokenGeneration, u.Disabled }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (user is null || user.Disabled)
            return null;
        return signer.VerifyProviderImage(token, Reference(channelId, hash), user.TokenGeneration) == MediaTokenStatus.Valid ? info.UserId : null;
    }

    private static string Reference(Guid channelId, string hash) =>
        string.Create(CultureInfo.InvariantCulture, $"channel-logo:{channelId:N}:{hash}");
}
