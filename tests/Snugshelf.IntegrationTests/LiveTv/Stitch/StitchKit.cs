using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.LiveTv.Play;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Jobs;

namespace Snugshelf.IntegrationTests.LiveTv.Stitch;

/// <summary>
/// Helpers of the <c>m6-stitch</c> tests on top of <see cref="LivePlayRig"/> and <see cref="PlaybackHarness"/>:
/// <c>decide</c> with <c>channelId</c>/<c>preloadFor</c>, session rows, item-less channels, a higher-ranked second version,
/// removed and unplayable items and channels with track rules.
/// </summary>
internal static class StitchKit
{
    private static readonly TimeSpan JobWait = TimeSpan.FromMinutes(2);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The browser profile of the WebUI: MP4 plays direct, MKV remuxes.</summary>
    public static object Profile => Profiles.Browser;

    /// <summary><c>POST /playback/decide</c> with the channel fields; the answer is not checked.</summary>
    public static Task<HttpResponseMessage> DecideAsync(AuthHost host, AuthTokens tokens, Guid itemId, Guid? channelId, long? positionTicks = null,
        Guid? preloadFor = null, Guid? sessionId = null, Guid? audioStreamId = null, string? uiLanguage = null) =>
        PlaybackHarness.SendDecideAsync(host, tokens, new
        {
            itemId, channelId, preloadFor, sessionId, positionTicks, audioStreamId, uiLanguage, deviceProfile = Profile,
        }, Ct);

    /// <summary>Like <see cref="DecideAsync"/>, expects 200.</summary>
    public static async Task<DecideResponse> DecideOkAsync(AuthHost host, AuthTokens tokens, Guid itemId, Guid? channelId, long? positionTicks = null,
        Guid? preloadFor = null, Guid? sessionId = null, Guid? audioStreamId = null, string? uiLanguage = null)
    {
        using var response = await DecideAsync(host, tokens, itemId, channelId, positionTicks, preloadFor, sessionId, audioStreamId, uiLanguage);
        return await OkAsync<DecideResponse>(response);
    }

    public static async Task<T> OkAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(PlaybackHarness.Json, Ct))!;
    }

    /// <summary>Status and <c>code</c> of a problem answer.</summary>
    public static async Task<(HttpStatusCode Status, string? Code)> ProblemAsync(HttpResponseMessage response) =>
        (response.StatusCode, await AuthHost.CodeAsync(response, Ct));

    public static async Task<PlaybackSession> SessionAsync(AuthHost host, Guid sessionId)
    {
        await using var db = await host.DbAsync(Ct);
        return await db.PlaybackSessions.AsNoTracking().SingleAsync(s => s.Id == sessionId, Ct);
    }

    public static async Task<int> SessionCountAsync(AuthHost host)
    {
        await using var db = await host.DbAsync(Ct);
        return await db.PlaybackSessions.CountAsync(Ct);
    }

    /// <summary>
    /// A channel created through the API (no blocks unless the caller adds programs), then <c>now</c> asked until it answers
    /// 200: every 503 enqueues <c>channel-schedule</c>, so the next ended job of the channel is awaited before asking again.
    /// The clock is not touched.
    /// </summary>
    public static async Task<Guid> CreateChannelAsync(AuthHost host, AuthTokens owner, string? audioLanguage = null,
        ChannelSubtitleRule subtitleRule = ChannelSubtitleRule.Off, string? subtitleLanguage = null)
    {
        var ended = System.Threading.Channels.Channel.CreateUnbounded<Guid>();
        using var subscription = host.Service<IEventBus>().Subscribe<JobChanged>(e =>
        {
            if (e.Job.Kind == JobKinds.ChannelSchedule && e.Job.TargetId is { } target
                && e.Job.State is JobState.Succeeded or JobState.Failed or JobState.Interrupted)
                ended.Writer.TryWrite(target);
        });
        using var created = await host.SendJsonAsync(HttpMethod.Post, "/api/v1/channels", owner.AccessToken, new
        {
            name = $"Stitch {Guid.CreateVersion7():N}",
            visibility = "allUsers",
            memberIds = Array.Empty<Guid>(),
            playback = "clientStitching",
            profileKey = "1080p",
            audioLanguage,
            subtitleRule = subtitleRule.ToString().ToLowerInvariant(),
            subtitleLanguage,
            timeZone = "UTC",
        }, Ct);
        var channelId = (await CreatedAsync<ChannelView>(created)).Id;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(JobWait);
        while (true)
        {
            using (var now = await host.SendAsync(HttpMethod.Get, $"/api/v1/channels/{channelId}/now", owner.AccessToken, Ct))
            {
                if (now.StatusCode == HttpStatusCode.OK)
                    return channelId;
                Assert.True(now.StatusCode == HttpStatusCode.ServiceUnavailable, await now.Content.ReadAsStringAsync(Ct));
            }
            while (await ended.Reader.ReadAsync(deadline.Token) != channelId)
            {
            }
        }
    }

    /// <summary>A channel of <paramref name="owner"/> with visibility <c>selected</c> and no members: hidden from every other user.</summary>
    public static async Task<Guid> CreateHiddenChannelAsync(AuthHost host, AuthTokens owner)
    {
        using var created = await host.SendJsonAsync(HttpMethod.Post, "/api/v1/channels", owner.AccessToken, new
        {
            name = $"Hidden {Guid.CreateVersion7():N}", visibility = "selected", memberIds = Array.Empty<Guid>(), playback = "clientStitching",
            profileKey = "1080p", subtitleRule = "off", timeZone = "UTC",
        }, Ct);
        return (await CreatedAsync<ChannelView>(created)).Id;
    }

    /// <summary><c>POST /channels/{id}/play</c> with <paramref name="body"/>; the answer is not checked.</summary>
    public static Task<HttpResponseMessage> PlayAsync(AuthHost host, AuthTokens tokens, Guid channelId, object body) =>
        host.SendJsonAsync(HttpMethod.Post, $"/api/v1/channels/{channelId}/play", tokens.AccessToken, body, Ct);

    /// <summary>The problem body of a 404 <c>channel.not_found</c> without its trace id, for comparing bodies.</summary>
    public static async Task<string> ChannelNotFoundBodyAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var node = System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();
        Assert.Equal(LiveTvErrors.ChannelNotFound, node[Snugshelf.Server.Http.ProblemCodes.Extension]!.GetValue<string>());
        node.Remove("traceId");
        return node.ToJsonString();
    }

    /// <summary>
    /// A content program of <paramref name="itemId"/> on <paramref name="channelId"/> from <paramref name="startsAt"/> for
    /// <paramref name="length"/>, written through the DB next to the dead-air programs of a channel without blocks;
    /// <paramref name="entryId"/> = the schedule entry that produced it.
    /// </summary>
    public static async Task<long> AddProgramAsync(AuthHost host, Guid channelId, Guid itemId, Guid? versionId, DateTimeOffset startsAt, TimeSpan length,
        Guid? entryId = null)
    {
        await using var db = await host.DbAsync(Ct);
        var program = new ChannelProgram
        {
            ChannelId = channelId, ItemId = itemId, MediaVersionId = versionId, StartsAt = startsAt, EndsAt = startsAt + length, EntryId = entryId,
            InPointTicks = 0, OutPointTicks = length.Ticks, Role = ProgramRole.Content, GroupId = long.MaxValue / 2, Title = "Stitch test",
        };
        db.ChannelPrograms.Add(program);
        await db.SaveChangesAsync(Ct);
        return program.Id;
    }

    /// <summary>
    /// A second version of <paramref name="media"/> ranked above the original by <see cref="MediaParts.DefaultVersion"/>:
    /// <c>Height</c> + 360, a copy of the generated file next to it (file paths are unique) and copies of its stream rows.
    /// </summary>
    public static async Task<Guid> AddHigherVersionAsync(AuthHost host, PlaybackMedia media)
    {
        await using var db = await host.DbAsync(Ct);
        var original = await db.MediaVersions.AsNoTracking().Include(v => v.Files).ThenInclude(f => f.Streams).SingleAsync(v => v.Id == media.VersionId, Ct);
        var clone = new MediaVersion
        {
            ItemId = original.ItemId, Container = original.Container, Width = original.Width, Height = (original.Height ?? 0) + 360,
            VideoRange = original.VideoRange, Runtime = original.Runtime, Bitrate = original.Bitrate,
        };
        db.Add(clone);
        foreach (var file in original.Files)
        {
            var path = Path.Combine(Path.GetDirectoryName(file.Path)!, $"clone-{clone.Id:N}{Path.GetExtension(file.Path)}");
            File.Copy(file.Path, path);
            var copy = new MediaFile
            {
                MediaVersionId = clone.Id, Path = path, Size = file.Size, MTime = file.MTime, LibraryFolderId = file.LibraryFolderId,
                PartNumber = file.PartNumber, Runtime = file.Runtime,
            };
            db.Add(copy);
            db.AddRange(file.Streams.Select(s => CopyOf(s, copy.Id)));
        }
        await db.SaveChangesAsync(Ct);
        var versions = await db.MediaVersions.AsNoTracking().Include(v => v.Files).ThenInclude(f => f.Streams)
            .Where(v => v.ItemId == original.ItemId && v.RemovedAt == null).ToListAsync(Ct);
        Assert.Equal(clone.Id, MediaParts.DefaultVersion(versions)!.Id);
        return clone.Id;
    }

    /// <summary>Points the program at <paramref name="programId"/> at <paramref name="versionId"/> through the DB.</summary>
    public static async Task SetProgramVersionAsync(AuthHost host, long programId, Guid versionId)
    {
        await using var db = await host.DbAsync(Ct);
        Assert.Equal(1, await db.ChannelPrograms.Where(p => p.Id == programId).ExecuteUpdateAsync(u => u.SetProperty(p => p.MediaVersionId, versionId), Ct));
    }

    public static async Task RemoveVersionAsync(AuthHost host, Guid versionId, DateTimeOffset at)
    {
        await using var db = await host.DbAsync(Ct);
        var version = await db.MediaVersions.SingleAsync(v => v.Id == versionId, Ct);
        version.RemovedAt = at;
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>Marks the item removed (<c>RemovedAt</c>) while every program keeps its <c>ItemId</c>.</summary>
    public static async Task RemoveItemAsync(AuthHost host, Guid itemId, DateTimeOffset at)
    {
        await using var db = await host.DbAsync(Ct);
        var item = await db.Items.SingleAsync(i => i.Id == itemId, Ct);
        item.RemovedAt = at;
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>Marks every file of the version missing, so the item has no playable file.</summary>
    public static async Task MarkFilesMissingAsync(AuthHost host, Guid versionId, DateTimeOffset at)
    {
        await using var db = await host.DbAsync(Ct);
        foreach (var file in await db.MediaFiles.Where(f => f.MediaVersionId == versionId).ToListAsync(Ct))
            file.MissingSince = at;
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>Adds a stream row to the first file of the version (the decision reads only the rows).</summary>
    public static async Task<Guid> AddStreamAsync(AuthHost host, Guid versionId, MediaStreamType type, int index, string language, string codec,
        bool isDefault = false, bool isForced = false)
    {
        await using var db = await host.DbAsync(Ct);
        var fileId = await db.MediaFiles.Where(f => f.MediaVersionId == versionId).OrderBy(f => f.Path).Select(f => f.Id).FirstAsync(Ct);
        var stream = new MediaStream
        {
            MediaFileId = fileId, Index = index, Type = type, Codec = codec, Language = language, IsDefault = isDefault, IsForced = isForced,
            Channels = type == MediaStreamType.Audio ? 2 : null,
        };
        db.Add(stream);
        await db.SaveChangesAsync(Ct);
        return stream.Id;
    }

    /// <summary>Stream rows of the version's first file by index.</summary>
    public static async Task<List<MediaStream>> StreamsAsync(AuthHost host, Guid versionId)
    {
        await using var db = await host.DbAsync(Ct);
        return await db.MediaStreams.AsNoTracking().Where(s => db.MediaFiles.Any(f => f.Id == s.MediaFileId && f.MediaVersionId == versionId))
            .OrderBy(s => s.Index).ToListAsync(Ct);
    }

    /// <summary>
    /// Clears the channel's <c>SubtitleLanguage</c> through the DB: the API refuses rule <c>Language</c> without one, the
    /// decide must still cope with such a row.
    /// </summary>
    public static async Task ClearSubtitleLanguageAsync(AuthHost host, Guid channelId)
    {
        await using var db = await host.DbAsync(Ct);
        var channel = await db.Channels.SingleAsync(c => c.Id == channelId, Ct);
        channel.SubtitleLanguage = null;
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>The user's playback preferences through the DB.</summary>
    public static async Task SetPrefsAsync(AuthHost host, Guid userId, PlaybackPrefs prefs)
    {
        await using var db = await host.DbAsync(Ct);
        var user = await db.Users.SingleAsync(u => u.Id == userId, Ct);
        user.PlaybackPrefs = PlaybackJson.Serialize(prefs);
        await db.SaveChangesAsync(Ct);
    }

    /// <summary><c>PATCH /users/{id}</c> with <c>maxStreams</c>, expects success.</summary>
    public static async Task SetMaxStreamsAsync(AuthHost host, AuthTokens admin, Guid userId, int maxStreams)
    {
        using var patch = await host.SendJsonAsync(HttpMethod.Patch, $"/api/v1/users/{userId}", admin.AccessToken, new { maxStreams }, Ct);
        Assert.True(patch.IsSuccessStatusCode, await patch.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<T> CreatedAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(PlaybackHarness.Json, Ct))!;
    }

    private static MediaStream CopyOf(MediaStream s, Guid fileId) => new()
    {
        MediaFileId = fileId, Index = s.Index, Type = s.Type, Codec = s.Codec, Language = s.Language, Channels = s.Channels, IsDefault = s.IsDefault,
        IsForced = s.IsForced, ExternalPath = s.ExternalPath, Profile = s.Profile, BitDepth = s.BitDepth, Width = s.Width, Height = s.Height,
        SampleRate = s.SampleRate, Title = s.Title,
    };
}
