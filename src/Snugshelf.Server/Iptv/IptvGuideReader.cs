using Microsoft.AspNetCore.WebUtilities;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.LiveTv;
using Snugshelf.Metadata.Items;

namespace Snugshelf.Server.Iptv;

/// <summary>The channels and programmes of one XMLTV answer.</summary>
public sealed record IptvGuide(IReadOnlyList<IptvChannel> Channels, IReadOnlyList<IptvProgramme> Programmes);

/// <summary>
/// Reads the XMLTV content for a viewer (work package m6-iptv, Scope 1): the folded guide programs of the visible
/// channels from schedule-clock now - 1 h to now + <c>LiveTv:HorizonHours</c>, through <see cref="ILiveTvChannels.GuideAsync"/>
/// in windows of at most 24 h, deduplicated by program id (a program crossing a window border comes twice), with the
/// item details of <see cref="ItemService.GuideDetailsAsync"/> by role (D165): a series entry the viewer sees is titled by its
/// series with the entry title as sub-title, a kind with content kind movie gets description, category and year, anything
/// else only the program title.
/// </summary>
public static class IptvGuideReader
{
    public static readonly TimeSpan PastWindow = TimeSpan.FromHours(1);

    public static readonly TimeSpan MaxWindow = TimeSpan.FromHours(24);

    public static async Task<LiveTvResult<IptvGuide>> ReadAsync(ILiveTvChannels channels, ItemService items, IItemKinds kinds, ItemViewer viewer,
        DateTimeOffset now, int horizonHours, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(viewer);
        var from = now - PastWindow;
        var to = now + TimeSpan.FromHours(horizonHours);
        IReadOnlyList<IptvChannel>? guideChannels = null;
        var programs = new Dictionary<long, (Guid ChannelId, ProgramView Program)>();
        for (var start = from; start < to; start += MaxWindow)
        {
            var end = start + MaxWindow < to ? start + MaxWindow : to;
            var window = await channels.GuideAsync(viewer, start, end, null, cancellationToken).ConfigureAwait(false);
            if (!window.Succeeded)
                return LiveTvResult<IptvGuide>.Fail(window.Status, window.Code!, window.Message ?? "");
            guideChannels ??= [.. window.Value!.Select(c => new IptvChannel(c.Id, c.Number, c.Name, LogoHashOf(c.LogoUrl)))];
            foreach (var channel in window.Value!)
            {
                foreach (var program in channel.Programs)
                    programs.TryAdd(program.Id, (channel.Id, program));
            }
        }

        var itemIds = programs.Values.Select(p => p.Program.ItemId).OfType<Guid>().Distinct().ToList();
        var details = (await items.GuideDetailsAsync(viewer, itemIds, cancellationToken).ConfigureAwait(false)).ToDictionary(d => d.Id);
        var programmes = programs.Values.Select(p => Programme(kinds, p.ChannelId, p.Program,
            p.Program.ItemId is { } itemId ? details.GetValueOrDefault(itemId) : null)).ToList();
        return LiveTvResult<IptvGuide>.Ok(new IptvGuide(guideChannels ?? [], programmes));
    }

    /// <summary>The hash <c>v</c> of a channel's signed logo URL (<c>.../logo?v=&lt;hash&gt;&amp;st=...</c>), null without a logo.</summary>
    public static string? LogoHashOf(string? logoUrl)
    {
        var query = logoUrl?.IndexOf('?', StringComparison.Ordinal) ?? -1;
        if (query < 0)
            return null;
        return QueryHelpers.ParseQuery(logoUrl![query..]).TryGetValue("v", out var hash) && hash.ToString() is { Length: > 0 } value ? value : null;
    }

    private static IptvProgramme Programme(IItemKinds kinds, Guid channelId, ProgramView program, ItemGuideDetails? item)
    {
        var descriptor = item is null ? null : kinds.Describe(item.Kind);
        if (item is not null && descriptor?.Role == ItemKindRole.SeriesEntry)
        {
            return new IptvProgramme(channelId, program.Id, item.ShowTitle ?? program.Title, program.StartsAt, program.EndsAt,
                item.Title, item.Overview, IptvCategory.Series, item.Season, item.Episode, null);
        }
        if (item is not null && descriptor?.ContentKind == ContentKind.Movie)
        {
            return new IptvProgramme(channelId, program.Id, program.Title, program.StartsAt, program.EndsAt,
                null, item.Overview, IptvCategory.Movie, null, null, item.Year);
        }
        return new IptvProgramme(channelId, program.Id, program.Title, program.StartsAt, program.EndsAt, null, null, null, null, null, null);
    }
}
