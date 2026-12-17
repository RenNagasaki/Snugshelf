using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.LiveTv.Schedule;

/// <summary>
/// The export keys <c>channels</c>, <c>channelMemberships</c> and <c>fillerPresets</c> of plan <c>m6-schedule</c> T6:
/// only with <c>scope=full</c>, sources as id plus external ids, a removed or purged source as id only, no other user's
/// ids or names. Both providers.
/// </summary>
public sealed class ExportTests(PostgresFixture postgres)
{
    private const string T0 = "2026-12-01T12:00:00.0000000+00:00";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonObject> ExportAsync(ItemHost host, Guid userId, string scope)
    {
        var response = await host.SendAsync(HttpMethod.Get, $"/users/me/export?scope={scope}", userId: userId);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        return JsonNode.Parse(text)!.AsObject();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Full_export_contains_own_channels_with_schedule_memberships_and_presets(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var owner = await host.AddUserAsync();
        var other = await host.AddUserAsync();
        var seed = new ScheduleSeed();
        var movies = seed.Library(LibraryTypeNames.Movies);
        var deleting = seed.Library(LibraryTypeNames.Movies);
        deleting.DeletingAt = ScheduleSeed.T0;
        var matrix = seed.Playable(movies, VideoKinds.Movie, "The Matrix");
        var removed = seed.Item(movies, VideoKinds.Movie, "Removed", removedAt: ScheduleSeed.T0);
        var purging = seed.Playable(deleting, VideoKinds.Movie, "Purging");
        var ownList = seed.Playlist(owner, matrix);
        var foreignList = seed.Playlist(other, matrix);
        var channel = seed.Channel(owner, 7);
        channel.Description = "Films all day";
        channel.Visibility = ChannelVisibility.Selected;
        channel.LogoHash = "abc123";
        channel.RoundStartMinutes = 30;
        channel.AgeRating = 16;
        var othersChannel = seed.Channel(other, 9);
        othersChannel.Name = "Neighbour TV";
        var ads = new FillerPreset
        {
            OwnerUserId = owner, Name = "Ads", Role = FillerRole.PreRoll, Condition = FillerCondition.KindChange, ClipCount = 2,
            Order = FillerOrder.Random, ClipLibraryId = movies.Id, ClipTag = "ads", CreatedAt = ScheduleSeed.T0, UpdatedAt = ScheduleSeed.T0,
            Version = 4,
        };
        var breaks = new FillerPreset
        {
            OwnerUserId = owner, Name = "Breaks", Role = FillerRole.MidRoll, Condition = FillerCondition.Always,
            MidRollMode = MidRollMode.Interval, IntervalMinutes = 20, CreatedAt = ScheduleSeed.T0.AddMinutes(1), UpdatedAt = ScheduleSeed.T0.AddMinutes(1),
        };
        var foreignPreset = new FillerPreset
        {
            OwnerUserId = other, Name = "Secret preset", Role = FillerRole.Tail, CreatedAt = ScheduleSeed.T0, UpdatedAt = ScheduleSeed.T0,
        };
        var morning = new ScheduleBlock
        {
            ChannelId = channel.Id, Index = 0, Days = WeekDays.Monday | WeekDays.Friday | WeekDays.Sunday, StartLocal = new TimeOnly(6, 0),
            Name = "Morning",
        };
        var evening = new ScheduleBlock { ChannelId = channel.Id, Index = 1, Days = WeekDays.Saturday, StartLocal = new TimeOnly(20, 30) };
        var random = new ScheduleEntry
        {
            BlockId = morning.Id, Index = 0, SourceKind = ScheduleSourceKind.Movie, SourceItemId = matrix.Id, Order = ScheduleOrder.Random,
            PlayMode = SchedulePlayMode.Count, Count = 2, MinRepeatDistance = 3, CustomTitle = "Matrix hour",
        };
        var list = new ScheduleEntry
        {
            BlockId = morning.Id, Index = 1, SourceKind = ScheduleSourceKind.Playlist, SourcePlaylistId = ownList.Id,
            Order = ScheduleOrder.Shuffle, PlayMode = SchedulePlayMode.Flood, FixedStartLocal = new TimeOnly(9, 15), KeepMultiPartTogether = true,
        };
        var gone = new ScheduleEntry
        {
            BlockId = evening.Id, Index = 0, SourceKind = ScheduleSourceKind.Movie, SourceItemId = removed.Id,
            Order = ScheduleOrder.Chronological, PlayMode = SchedulePlayMode.Duration, DurationMinutes = 90,
        };
        var purged = new ScheduleEntry
        {
            BlockId = evening.Id, Index = 1, SourceKind = ScheduleSourceKind.Movie, SourceItemId = purging.Id,
            Order = ScheduleOrder.Chronological, PlayMode = SchedulePlayMode.One,
        };
        var foreign = new ScheduleEntry
        {
            BlockId = evening.Id, Index = 2, SourceKind = ScheduleSourceKind.Playlist, SourcePlaylistId = foreignList.Id,
            Order = ScheduleOrder.Chronological, PlayMode = SchedulePlayMode.One,
        };
        var comedyPin = new ChannelAudioPin
        {
            ChannelId = channel.Id, ItemId = matrix.Id, StreamIndex = 2, Language = "ger", Title = "Comedy", Channels = 2,
            CreatedAt = ScheduleSeed.T0.AddMinutes(1), UpdatedAt = ScheduleSeed.T0.AddMinutes(1),
        };
        var removedPin = new ChannelAudioPin
        {
            ChannelId = channel.Id, ItemId = removed.Id, StreamIndex = 1, CreatedAt = ScheduleSeed.T0, UpdatedAt = ScheduleSeed.T0,
        };
        var foreignPin = new ChannelAudioPin
        {
            ChannelId = othersChannel.Id, ItemId = matrix.Id, StreamIndex = 7, CreatedAt = ScheduleSeed.T0, UpdatedAt = ScheduleSeed.T0,
        };
        await using (var db = await host.ContextAsync())
        {
            await seed.SaveAsync(db);
            db.AddRange(ads, breaks, foreignPreset, morning, evening, random, list, gone, purged, foreign, comedyPin, removedPin, foreignPin);
            db.ChannelFillers.AddRange(
                new ChannelFiller { ChannelId = channel.Id, Role = FillerRole.PreRoll, FillerPresetId = ads.Id },
                new ChannelFiller { ChannelId = channel.Id, Role = FillerRole.Tail, FillerPresetId = foreignPreset.Id },
                new ChannelFiller { ChannelId = channel.Id, Role = FillerRole.MidRoll, FillerPresetId = breaks.Id, BlockId = evening.Id });
            db.ChannelMembers.AddRange(
                new ChannelMember { ChannelId = channel.Id, UserId = other },
                new ChannelMember { ChannelId = othersChannel.Id, UserId = owner });
            db.ExternalIds.AddRange(
                new ExternalId { ItemId = matrix.Id, Provider = "tmdb", Value = "603" },
                new ExternalId { ItemId = matrix.Id, Provider = "imdb", Value = "tt0133093" },
                new ExternalId { ItemId = removed.Id, Provider = "tmdb", Value = "11" },
                new ExternalId { ItemId = purging.Id, Provider = "tmdb", Value = "12" });
            await db.SaveChangesAsync(Ct);
        }

        var full = await ExportAsync(host, owner, "full");

        var expected = new JsonObject
        {
            ["id"] = channel.Id.ToString("D"),
            ["number"] = 7,
            ["name"] = "Channel 7",
            ["description"] = "Films all day",
            ["ownerUserId"] = owner.ToString("D"),
            ["visibility"] = "Selected",
            ["playback"] = "Default",
            ["timeZone"] = "UTC",
            ["roundStartMinutes"] = 30,
            ["profileKey"] = "1080p",
            ["lowProfileKey"] = null,
            ["audioLanguage"] = null,
            ["subtitleRule"] = "Off",
            ["subtitleLanguage"] = null,
            ["logoPosition"] = "TopLeft",
            ["logoMode"] = "Always",
            ["ageRating"] = 16,
            ["hasUnrated"] = false,
            ["ratingStale"] = false,
            ["createdAt"] = T0,
            ["updatedAt"] = T0,
            ["version"] = 3,
            ["schedule"] = new JsonObject
            {
                ["version"] = 5,
                ["blocks"] = new JsonArray(
                    new JsonObject
                    {
                        ["id"] = morning.Id.ToString("D"),
                        ["name"] = "Morning",
                        ["days"] = new JsonArray("Monday", "Friday", "Sunday"),
                        ["startLocal"] = "06:00:00",
                        ["entries"] = new JsonArray(
                            new JsonObject
                            {
                                ["id"] = random.Id.ToString("D"),
                                ["sourceKind"] = "Movie",
                                ["source"] = new JsonObject
                                {
                                    ["itemId"] = matrix.Id.ToString("D"),
                                    ["externalIds"] = new JsonObject { ["imdb"] = "tt0133093", ["tmdb"] = "603" },
                                },
                                ["order"] = "Random",
                                ["playMode"] = "Count",
                                ["count"] = 2,
                                ["durationMinutes"] = null,
                                ["fixedStartLocal"] = null,
                                ["minRepeatDistance"] = 3,
                                ["customTitle"] = "Matrix hour",
                                ["keepMultiPartTogether"] = false,
                            },
                            new JsonObject
                            {
                                ["id"] = list.Id.ToString("D"),
                                ["sourceKind"] = "Playlist",
                                ["source"] = new JsonObject { ["playlistName"] = ownList.Name },
                                ["order"] = "Shuffle",
                                ["playMode"] = "Flood",
                                ["count"] = null,
                                ["durationMinutes"] = null,
                                ["fixedStartLocal"] = "09:15:00",
                                ["minRepeatDistance"] = null,
                                ["customTitle"] = null,
                                ["keepMultiPartTogether"] = true,
                            }),
                        ["fillers"] = new JsonArray(),
                    },
                    new JsonObject
                    {
                        ["id"] = evening.Id.ToString("D"),
                        ["name"] = null,
                        ["days"] = new JsonArray("Saturday"),
                        ["startLocal"] = "20:30:00",
                        ["entries"] = new JsonArray(
                            new JsonObject
                            {
                                ["id"] = gone.Id.ToString("D"),
                                ["sourceKind"] = "Movie",
                                ["source"] = new JsonObject { ["itemId"] = removed.Id.ToString("D") },
                                ["order"] = "Chronological",
                                ["playMode"] = "Duration",
                                ["count"] = null,
                                ["durationMinutes"] = 90,
                                ["fixedStartLocal"] = null,
                                ["minRepeatDistance"] = null,
                                ["customTitle"] = null,
                                ["keepMultiPartTogether"] = false,
                            },
                            new JsonObject
                            {
                                ["id"] = purged.Id.ToString("D"),
                                ["sourceKind"] = "Movie",
                                ["source"] = new JsonObject { ["itemId"] = purging.Id.ToString("D") },
                                ["order"] = "Chronological",
                                ["playMode"] = "One",
                                ["count"] = null,
                                ["durationMinutes"] = null,
                                ["fixedStartLocal"] = null,
                                ["minRepeatDistance"] = null,
                                ["customTitle"] = null,
                                ["keepMultiPartTogether"] = false,
                            },
                            new JsonObject
                            {
                                ["id"] = foreign.Id.ToString("D"),
                                ["sourceKind"] = "Playlist",
                                ["source"] = new JsonObject { ["playlistName"] = null },
                                ["order"] = "Chronological",
                                ["playMode"] = "One",
                                ["count"] = null,
                                ["durationMinutes"] = null,
                                ["fixedStartLocal"] = null,
                                ["minRepeatDistance"] = null,
                                ["customTitle"] = null,
                                ["keepMultiPartTogether"] = false,
                            }),
                        ["fillers"] = new JsonArray(new JsonObject { ["role"] = "MidRoll", ["presetName"] = "Breaks" }),
                    }),
                ["fillers"] = new JsonArray(
                    new JsonObject { ["role"] = "PreRoll", ["presetName"] = "Ads" },
                    new JsonObject { ["role"] = "Tail", ["presetName"] = null }),
            },
            ["audioPins"] = new JsonArray(
                new JsonObject
                {
                    ["itemId"] = removed.Id.ToString("D"), ["streamIndex"] = 1, ["language"] = null, ["title"] = null, ["channels"] = null,
                },
                new JsonObject
                {
                    ["itemId"] = matrix.Id.ToString("D"), ["streamIndex"] = 2, ["language"] = "ger", ["title"] = "Comedy", ["channels"] = 2,
                }),
        };
        Assert.Equal(new JsonArray(expected).ToJsonString(), full["channels"]!.ToJsonString());

        var memberships = new JsonArray(new JsonObject
        {
            ["channelId"] = othersChannel.Id.ToString("D"),
            ["number"] = 9,
            ["name"] = "Neighbour TV",
        });
        Assert.Equal(memberships.ToJsonString(), full["channelMemberships"]!.ToJsonString());

        var presets = new JsonArray(
            new JsonObject
            {
                ["id"] = ads.Id.ToString("D"), ["name"] = "Ads", ["role"] = "PreRoll", ["condition"] = "KindChange", ["midRollMode"] = null,
                ["intervalMinutes"] = null, ["minSpacingMinutes"] = 8, ["clipCount"] = 2, ["order"] = "Random",
                ["clipLibraryId"] = movies.Id.ToString("D"), ["clipTag"] = "ads", ["createdAt"] = T0, ["updatedAt"] = T0, ["version"] = 4,
            },
            new JsonObject
            {
                ["id"] = breaks.Id.ToString("D"), ["name"] = "Breaks", ["role"] = "MidRoll", ["condition"] = "Always", ["midRollMode"] = "Interval",
                ["intervalMinutes"] = 20, ["minSpacingMinutes"] = 8, ["clipCount"] = 1, ["order"] = "Shuffle", ["clipLibraryId"] = null,
                ["clipTag"] = null, ["createdAt"] = "2026-12-01T12:01:00.0000000+00:00", ["updatedAt"] = "2026-12-01T12:01:00.0000000+00:00",
                ["version"] = 0,
            });
        Assert.Equal(presets.ToJsonString(), full["fillerPresets"]!.ToJsonString());

        var text = full.ToJsonString();
        Assert.DoesNotContain(other.ToString("D"), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(other.ToString("N"), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(foreignList.Name, text, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret preset", text, StringComparison.Ordinal);
        Assert.DoesNotContain("abc123", text, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task History_export_has_no_live_tv_keys_and_a_user_without_channels_gets_empty_lists(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var owner = await host.AddUserAsync();
        var bystander = await host.AddUserAsync();
        var seed = new ScheduleSeed();
        seed.Channel(owner, 1);
        await using (var db = await host.ContextAsync())
        {
            await seed.SaveAsync(db);
            db.FillerPresets.Add(new FillerPreset { OwnerUserId = owner, Name = "Ads", CreatedAt = ScheduleSeed.T0, UpdatedAt = ScheduleSeed.T0 });
            await db.SaveChangesAsync(Ct);
        }

        var history = await ExportAsync(host, owner, "history");
        var empty = await ExportAsync(host, bystander, "full");

        Assert.False(history.ContainsKey("channels"));
        Assert.False(history.ContainsKey("channelMemberships"));
        Assert.False(history.ContainsKey("fillerPresets"));
        Assert.Equal("[]", empty["channels"]!.ToJsonString());
        Assert.Equal("[]", empty["channelMemberships"]!.ToJsonString());
        Assert.Equal("[]", empty["fillerPresets"]!.ToJsonString());
    }
}
