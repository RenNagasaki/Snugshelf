using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data;
using Snugshelf.Data.Export;
using Snugshelf.Data.Items;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;

namespace Snugshelf.Streaming.LiveTv.Schedule.Maintenance;

/// <summary>
/// Export key <c>channels</c> (scope <c>full</c>): the user's own channels with their schedule. A source item goes as id
/// plus external ids (like <c>playlists</c>), a removed or purged one as id only; playlists and presets of another user
/// (left behind by an owner change) go without their name. Audio pins go with item id and the pinned track. No member
/// ids, no logo URL.
/// </summary>
public sealed class ChannelExportPart : IUserExportPart
{
    private const int ChunkSize = 500;

    private static readonly DayOfWeek[] Week =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    public string Key => "channels";

    public UserExportPartScope Scope => UserExportPartScope.Full;

    public async Task<JsonNode> ExportAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var channels = await db.Channels.AsNoTracking().Where(c => c.OwnerUserId == userId).OrderBy(c => c.Number)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var channelIds = channels.Select(c => c.Id).ToList();
        var blocks = new List<ScheduleBlock>();
        var fillers = new List<ChannelFiller>();
        var pins = new List<ChannelAudioPin>();
        foreach (var chunk in channelIds.Chunk(ChunkSize))
        {
            blocks.AddRange(await db.ScheduleBlocks.AsNoTracking().Where(b => chunk.Contains(b.ChannelId))
                .ToListAsync(cancellationToken).ConfigureAwait(false));
            fillers.AddRange(await db.ChannelFillers.AsNoTracking().Where(f => chunk.Contains(f.ChannelId))
                .ToListAsync(cancellationToken).ConfigureAwait(false));
            pins.AddRange(await db.ChannelAudioPins.AsNoTracking().Where(p => chunk.Contains(p.ChannelId))
                .ToListAsync(cancellationToken).ConfigureAwait(false));
        }
        var entries = new List<ScheduleEntry>();
        foreach (var chunk in blocks.Select(b => b.Id).Chunk(ChunkSize))
        {
            entries.AddRange(await db.ScheduleEntries.AsNoTracking().Where(e => chunk.Contains(e.BlockId))
                .ToListAsync(cancellationToken).ConfigureAwait(false));
        }

        var presetNames = new Dictionary<Guid, string>();
        foreach (var chunk in fillers.Select(f => f.FillerPresetId).Distinct().Chunk(ChunkSize))
        {
            foreach (var preset in await db.FillerPresets.AsNoTracking().Where(p => chunk.Contains(p.Id) && p.OwnerUserId == userId)
                         .Select(p => new { p.Id, p.Name }).ToListAsync(cancellationToken).ConfigureAwait(false))
                presetNames[preset.Id] = preset.Name;
        }
        var playlistNames = new Dictionary<Guid, string>();
        foreach (var chunk in entries.Where(e => e.SourcePlaylistId != null).Select(e => e.SourcePlaylistId!.Value).Distinct().Chunk(ChunkSize))
        {
            foreach (var playlist in await db.Playlists.AsNoTracking().Where(p => chunk.Contains(p.Id) && p.UserId == userId)
                         .Select(p => new { p.Id, p.Name }).ToListAsync(cancellationToken).ConfigureAwait(false))
                playlistNames[playlist.Id] = playlist.Name;
        }
        var present = new HashSet<Guid>();
        var externalIds = new Dictionary<Guid, List<(string Provider, string Value)>>();
        var existing = db.VisibleItemsFor(ItemViewer.Admin(userId));
        foreach (var chunk in entries.Where(e => e.SourceItemId != null).Select(e => e.SourceItemId!.Value).Distinct().Chunk(ChunkSize))
        {
            present.UnionWith(await existing.Where(i => chunk.Contains(i.Id)).Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false));
            foreach (var id in await db.ExternalIds.AsNoTracking().Where(e => chunk.Contains(e.ItemId))
                         .Select(e => new { e.ItemId, e.Provider, e.Value }).ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!externalIds.TryGetValue(id.ItemId, out var list))
                    externalIds[id.ItemId] = list = [];
                list.Add((id.Provider, id.Value));
            }
        }

        var blocksByChannel = blocks.ToLookup(b => b.ChannelId);
        var entriesByBlock = entries.ToLookup(e => e.BlockId);
        var fillersByChannel = fillers.ToLookup(f => f.ChannelId);
        var pinsByChannel = pins.ToLookup(p => p.ChannelId);
        JsonArray Fillers(IEnumerable<ChannelFiller> list) =>
            new([.. list.OrderBy(f => f.Role).Select(f => (JsonNode)new JsonObject
            {
                ["role"] = f.Role.ToString(),
                ["presetName"] = presetNames.GetValueOrDefault(f.FillerPresetId),
            })]);
        JsonObject Source(ScheduleEntry entry)
        {
            if (entry.SourcePlaylistId is { } playlistId)
                return new JsonObject { ["playlistName"] = playlistNames.GetValueOrDefault(playlistId) };
            if (entry.SourceItemId is not { } itemId)
                return new JsonObject();
            var source = new JsonObject { ["itemId"] = itemId.ToString("D") };
            if (present.Contains(itemId))
            {
                var ids = new JsonObject();
                foreach (var (provider, value) in (externalIds.GetValueOrDefault(itemId) ?? []).OrderBy(e => e.Provider, StringComparer.Ordinal))
                    ids[provider] = value;
                source["externalIds"] = ids;
            }
            return source;
        }

        var result = new JsonArray();
        foreach (var channel in channels)
        {
            var channelFillers = fillersByChannel[channel.Id].ToList();
            var blockNodes = new JsonArray();
            foreach (var block in blocksByChannel[channel.Id].OrderBy(b => b.Index))
            {
                blockNodes.Add(new JsonObject
                {
                    ["id"] = block.Id.ToString("D"),
                    ["name"] = block.Name,
                    ["days"] = new JsonArray([.. Week.Where(d => (block.Days & ScheduleCalendar.DayFlag(d)) != 0).Select(d => (JsonNode)d.ToString())]),
                    ["startLocal"] = Time(block.StartLocal),
                    ["entries"] = new JsonArray([.. entriesByBlock[block.Id].OrderBy(e => e.Index).Select(e => (JsonNode)new JsonObject
                    {
                        ["id"] = e.Id.ToString("D"),
                        ["sourceKind"] = e.SourceKind.ToString(),
                        ["source"] = Source(e),
                        ["order"] = e.Order.ToString(),
                        ["playMode"] = e.PlayMode.ToString(),
                        ["count"] = e.Count,
                        ["durationMinutes"] = e.DurationMinutes,
                        ["fixedStartLocal"] = e.FixedStartLocal is { } fixedStart ? Time(fixedStart) : null,
                        ["minRepeatDistance"] = e.MinRepeatDistance,
                        ["customTitle"] = e.CustomTitle,
                        ["keepMultiPartTogether"] = e.KeepMultiPartTogether,
                    })]),
                    ["fillers"] = Fillers(channelFillers.Where(f => f.BlockId == block.Id)),
                });
            }
            result.Add(new JsonObject
            {
                ["id"] = channel.Id.ToString("D"),
                ["number"] = channel.Number,
                ["name"] = channel.Name,
                ["description"] = channel.Description,
                ["ownerUserId"] = channel.OwnerUserId.ToString("D"),
                ["visibility"] = channel.Visibility.ToString(),
                ["playback"] = channel.Playback.ToString(),
                ["timeZone"] = channel.TimeZone,
                ["roundStartMinutes"] = channel.RoundStartMinutes,
                ["profileKey"] = channel.ProfileKey,
                ["lowProfileKey"] = channel.LowProfileKey,
                ["audioLanguage"] = channel.AudioLanguage,
                ["subtitleRule"] = channel.SubtitleRule.ToString(),
                ["subtitleLanguage"] = channel.SubtitleLanguage,
                ["logoPosition"] = channel.LogoPosition.ToString(),
                ["logoMode"] = channel.LogoMode.ToString(),
                ["ageRating"] = channel.AgeRating,
                ["hasUnrated"] = channel.HasUnrated,
                ["ratingStale"] = channel.RatingStale,
                ["createdAt"] = Instant(channel.CreatedAt),
                ["updatedAt"] = Instant(channel.UpdatedAt),
                ["version"] = channel.Version,
                ["schedule"] = new JsonObject
                {
                    ["version"] = channel.ScheduleVersion,
                    ["blocks"] = blockNodes,
                    ["fillers"] = Fillers(channelFillers.Where(f => f.BlockId == null)),
                },
                ["audioPins"] = new JsonArray([.. pinsByChannel[channel.Id].OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).Select(p => (JsonNode)new JsonObject
                {
                    ["itemId"] = p.ItemId.ToString("D"),
                    ["streamIndex"] = p.StreamIndex,
                    ["language"] = p.Language,
                    ["title"] = p.Title,
                    ["channels"] = p.Channels,
                })]),
            });
        }
        return result;
    }

    internal static string Instant(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);

    private static string Time(TimeOnly value) => value.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
}

/// <summary>Export key <c>channelMemberships</c> (scope <c>full</c>): channels the user was added to as a member.</summary>
public sealed class ChannelMembershipExportPart : IUserExportPart
{
    public string Key => "channelMemberships";

    public UserExportPartScope Scope => UserExportPartScope.Full;

    public async Task<JsonNode> ExportAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rows = await (from m in db.ChannelMembers.AsNoTracking()
                          join c in db.Channels.AsNoTracking() on m.ChannelId equals c.Id
                          where m.UserId == userId
                          orderby c.Number
                          select new { c.Id, c.Number, c.Name })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new JsonArray([.. rows.Select(r => (JsonNode)new JsonObject
        {
            ["channelId"] = r.Id.ToString("D"),
            ["number"] = r.Number,
            ["name"] = r.Name,
        })]);
    }
}

/// <summary>Export key <c>fillerPresets</c> (scope <c>full</c>): the user's own filler presets.</summary>
public sealed class FillerPresetExportPart : IUserExportPart
{
    public string Key => "fillerPresets";

    public UserExportPartScope Scope => UserExportPartScope.Full;

    public async Task<JsonNode> ExportAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var presets = await db.FillerPresets.AsNoTracking().Where(p => p.OwnerUserId == userId).OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new JsonArray([.. presets.Select(p => (JsonNode)new JsonObject
        {
            ["id"] = p.Id.ToString("D"),
            ["name"] = p.Name,
            ["role"] = p.Role.ToString(),
            ["condition"] = p.Condition.ToString(),
            ["midRollMode"] = p.MidRollMode?.ToString(),
            ["intervalMinutes"] = p.IntervalMinutes,
            ["minSpacingMinutes"] = p.MinSpacingMinutes,
            ["clipCount"] = p.ClipCount,
            ["order"] = p.Order.ToString(),
            ["clipLibraryId"] = p.ClipLibraryId?.ToString("D"),
            ["clipTag"] = p.ClipTag,
            ["createdAt"] = ChannelExportPart.Instant(p.CreatedAt),
            ["updatedAt"] = ChannelExportPart.Instant(p.UpdatedAt),
            ["version"] = p.Version,
        })]);
    }
}
