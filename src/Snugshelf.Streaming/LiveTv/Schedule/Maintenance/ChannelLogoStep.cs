using Microsoft.EntityFrameworkCore;
using Snugshelf.Data;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Streaming.LiveTv.Schedule.Api;

namespace Snugshelf.Streaming.LiveTv.Schedule.Maintenance;

/// <summary>
/// <c>housekeeping</c> step <c>channel-logos</c>: deletes files in <see cref="ChannelLogoFiles.Root"/> older than
/// <see cref="MinAge"/> unless their name is exactly <c>{channelId}-{hash}.{png|webp}</c> of a channel row with that
/// <c>LogoHash</c>; temp files of uploads therefore go too. User deletion removes channels in the data layer, which cannot
/// delete files; the age protects an upload between file move and commit. Files go in <see cref="HousekeepingStepResult.AfterCommit"/>.
/// </summary>
public sealed class ChannelLogoStep(ChannelLogoFiles logos) : IHousekeepingStep
{
    public static readonly TimeSpan MinAge = TimeSpan.FromHours(1);

    private const int ChunkSize = 500;

    private static readonly string[] Extensions = ["png", "webp"];

    public string Name => "channel-logos";

    public int Order => 88;

    public async Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var root = new DirectoryInfo(logos.Root);
        if (!root.Exists)
            return new HousekeepingStepResult(0);
        var orphans = new List<FileInfo>();
        var stored = new List<(FileInfo File, Guid ChannelId, string Hash)>();
        foreach (var file in root.EnumerateFiles())
        {
            if (context.Now.UtcDateTime - file.LastWriteTimeUtc <= MinAge)
                continue;
            if (TryParse(file.Name, out var channelId, out var hash))
                stored.Add((file, channelId, hash));
            else
                orphans.Add(file);
        }
        var current = new HashSet<(Guid, string)>();
        foreach (var chunk in stored.Select(l => l.ChannelId).Distinct().Chunk(ChunkSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows = await db.Channels.AsNoTracking().Where(c => chunk.Contains(c.Id) && c.LogoHash != null)
                .Select(c => new { c.Id, c.LogoHash }).ToListAsync(cancellationToken).ConfigureAwait(false);
            current.UnionWith(rows.Select(r => (r.Id, r.LogoHash!)));
        }
        orphans.AddRange(stored.Where(l => !current.Contains((l.ChannelId, l.Hash))).Select(l => l.File));
        if (orphans.Count == 0)
            return new HousekeepingStepResult(0);
        return new HousekeepingStepResult(orphans.Count, AfterCommit: new AfterCommit(() => Delete(orphans)));
    }

    /// <summary>Channel id and hash of a stored logo's file name (<see cref="ChannelLogoFiles.PathOf"/>); false for every other name.</summary>
    private static bool TryParse(string fileName, out Guid channelId, out string hash)
    {
        channelId = Guid.Empty;
        hash = "";
        var dot = fileName.IndexOf('.', StringComparison.Ordinal);
        if (dot < 0 || !Extensions.Contains(fileName[(dot + 1)..], StringComparer.Ordinal))
            return false;
        var stem = fileName[..dot];
        var dash = stem.LastIndexOf('-');
        if (dash <= 0 || dash == stem.Length - 1 || !Guid.TryParseExact(stem[..dash], "D", out channelId))
            return false;
        hash = stem[(dash + 1)..];
        return true;
    }

    private static void Delete(IEnumerable<FileInfo> files)
    {
        foreach (var file in files)
        {
            try
            {
                file.Delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // In use or already gone: the next run retries.
            }
        }
    }
}
