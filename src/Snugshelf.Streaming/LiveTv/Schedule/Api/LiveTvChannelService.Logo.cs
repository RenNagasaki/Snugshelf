using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Items;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Problems;
using Snugshelf.Streaming.LiveTv.Schedule.Audience;

namespace Snugshelf.Streaming.LiveTv.Schedule.Api;

/// <summary>
/// Channel logo (LIVE_TV "API", logo): the body is read up to 1 MiB plus one byte (more is 413), PNG or WebP by header
/// (otherwise 415), at most 1024 px per side (413). The file is written to a temp name and moved into place before the
/// commit; the old file goes after the commit. The anonymous GET checks the signature (<see cref="ChannelLogoFiles"/>)
/// and the signer's visibility.
/// </summary>
public sealed partial class LiveTvChannelService
{
    public const int MaxLogoBytes = 1024 * 1024;

    public const int MaxLogoSide = 1024;

    public async Task<LiveTvResult<LogoResult>> SetLogoAsync(ItemViewer viewer, Guid channelId, Stream content, string? contentType,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(content);
        ChannelWithAudience before;
        ChannelWithAudience? after;
        string hash;
        await using (await locks.AcquireAsync(JobLockKeys.Channel(channelId), cancellationToken).ConfigureAwait(false))
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var row = await audiences.LoadChannelAsync(db, channelId, cancellationToken).ConfigureAwait(false);
            if (Gate<LogoResult>(viewer, row, edit: true) is { } failure)
                return failure;
            before = row!;

            var bytes = await ReadLimitedAsync(content, MaxLogoBytes + 1, cancellationToken).ConfigureAwait(false);
            if (bytes.Length > MaxLogoBytes)
                return LiveTvResult<LogoResult>.Fail(StatusCodes.Status413PayloadTooLarge, LiveTvErrors.LogoTooLarge, "The logo is larger than 1 MiB.",
                    ProblemText.Of("problems.logo.too_large.file_size", ("max", MaxLogoBytes / (1024 * 1024))));
            if (LogoImage.Read(bytes) is not { } image)
                return LiveTvResult<LogoResult>.Fail(StatusCodes.Status415UnsupportedMediaType, LiveTvErrors.LogoUnsupported, "The logo must be PNG or WebP.");
            if (image.Width > MaxLogoSide || image.Height > MaxLogoSide)
                return LiveTvResult<LogoResult>.Fail(StatusCodes.Status413PayloadTooLarge, LiveTvErrors.LogoTooLarge, "The logo is larger than 1024 px per side.",
                    ProblemText.Of("problems.logo.too_large.dimensions", ("max", MaxLogoSide)));

            hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            Directory.CreateDirectory(logos.Root);
            var temp = logos.NewTempPath(channelId, hash, image.Extension);
            await File.WriteAllBytesAsync(temp, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(temp, logos.PathOf(channelId, hash, image.Extension), overwrite: true);

            var updated = await db.Channels.Where(c => c.Id == channelId).ExecuteUpdateAsync(u => u.SetProperty(c => c.LogoHash, hash),
                cancellationToken).ConfigureAwait(false);
            if (updated == 0)
            {
                logos.Delete(channelId, hash);
                return NotFound<LogoResult>();
            }
            after = await audiences.LoadChannelAsync(db, channelId, cancellationToken).ConfigureAwait(false);
            if (before.Channel.LogoHash is { } old && !string.Equals(old, hash, StringComparison.Ordinal))
                logos.Delete(channelId, old);
            var generation = await GenerationAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);
            if (after is not null)
                events.Updated(channelId, before.Audience, after.Audience);
            return LiveTvResult<LogoResult>.Ok(new LogoResult(logos.UrlFor(viewer.UserId, generation, channelId, hash)));
        }
    }

    public async Task<LiveTvResult<bool>> DeleteLogoAsync(ItemViewer viewer, Guid channelId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using (await locks.AcquireAsync(JobLockKeys.Channel(channelId), cancellationToken).ConfigureAwait(false))
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var row = await audiences.LoadChannelAsync(db, channelId, cancellationToken).ConfigureAwait(false);
            if (Gate<bool>(viewer, row, edit: true) is { } failure)
                return failure;
            if (row!.Channel.LogoHash is not { } hash)
                return LiveTvResult<bool>.Ok(true, StatusCodes.Status204NoContent);
            await db.Channels.Where(c => c.Id == channelId).ExecuteUpdateAsync(u => u.SetProperty(c => c.LogoHash, (string?)null), cancellationToken)
                .ConfigureAwait(false);
            logos.Delete(channelId, hash);
            events.Updated(channelId, row.Audience, row.Audience);
            return LiveTvResult<bool>.Ok(true, StatusCodes.Status204NoContent);
        }
    }

    public async Task<LiveTvResult<ChannelLogo>> OpenLogoAsync(Guid signerUserId, Guid channelId, string hash, CancellationToken cancellationToken)
    {
        var viewer = await visibility.GetViewerAsync(signerUserId, cancellationToken).ConfigureAwait(false);
        if (viewer is null)
            return NotFound<ChannelLogo>();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await audiences.LoadChannelAsync(db, channelId, cancellationToken).ConfigureAwait(false);
        if (Gate<ChannelLogo>(viewer, row, edit: false) is { } failure)
            return failure;
        if (!string.Equals(row!.Channel.LogoHash, hash, StringComparison.Ordinal) || logos.Find(channelId, hash) is not { } file)
            return NotFound<ChannelLogo>();
        return LiveTvResult<ChannelLogo>.Ok(new ChannelLogo(file.Path, file.ContentType));
    }

    private static async Task<byte[]> ReadLimitedAsync(Stream content, int limit, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        while (buffer.Length < limit)
        {
            var read = await content.ReadAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, limit - buffer.Length)), cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
}
