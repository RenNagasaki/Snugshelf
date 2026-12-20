using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Notices;
using Snugshelf.Data;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Streaming.LiveTv.Schedule.Maintenance;

/// <summary>
/// ADDONS.md 9.2 in start slot 12: a channel whose every filler preset draws from a library of a type not registered at
/// this start gets the admin notice <c>livetv.fillers_unavailable</c> (scope = channel id). The schedule skips those
/// fillers by itself, because the clip filter only takes filler-capable kinds of registered types.
/// </summary>
public sealed class FillersUnavailableStep(IDbContextFactory<SnugshelfDbContext> contexts, ILibraryTypeRegistry libraryTypes, IAdminNotices notices)
    : IStartupStep
{
    public int Slot => StartupSlots.CleanupRuns;

    public string Name => "livetv-fillers";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var sources = await (from filler in db.ChannelFillers.AsNoTracking()
                             join preset in db.FillerPresets on filler.FillerPresetId equals preset.Id
                             join channel in db.Channels on filler.ChannelId equals channel.Id
                             join library in db.Libraries on preset.ClipLibraryId equals (Guid?)library.Id into libraries
                             from library in libraries.DefaultIfEmpty()
                             select new { channel.Id, channel.Name, Type = library == null ? null : library.Type })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var channel in sources.GroupBy(s => (s.Id, s.Name)).OrderBy(g => g.Key.Name, StringComparer.Ordinal))
        {
            if (!channel.All(s => s.Type is { } type && !libraryTypes.IsRegistered(type)))
                continue;
            var types = string.Join(", ", channel.Select(s => s.Type).Distinct().Order(StringComparer.Ordinal));
            await notices.RaiseAsync(AdminNoticeSeverity.Warning, LiveTvNotices.FillersUnavailable, channel.Key.Id.ToString("D"),
                $"Channel '{channel.Key.Name}' plays no fillers: its filler libraries have the unavailable library type {types} (addon disabled or missing).",
                cancellationToken).ConfigureAwait(false);
        }
    }
}
