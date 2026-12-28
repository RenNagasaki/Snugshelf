using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.LiveTv;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Tests;
using Snugshelf.Streaming.LiveTv.Schedule.Api;

namespace Snugshelf.IntegrationTests.LiveTv.Schedule;

/// <summary>
/// Channel visibility on every endpoint of plan <c>m6-schedule</c> (T5, acceptance "Access"): a viewer below the rating,
/// without access to a non-clip library, a non-member of a <c>Selected</c> channel and any non-owner while stale get the
/// same 404 body as for a missing channel, and the channel is left out of the list and the guide; owner and admins see
/// it, a missing clip library access does not hide it, a visible non-owner gets 403 on writes. Every channel carries an
/// uploaded logo, so the anonymous logo GET answers 200 for the owner and its 404 for a hidden viewer comes from the
/// visibility gate, not from a missing file. Both providers.
/// </summary>
public sealed class ChannelAccessApiTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly byte[] Logo = LogoApiTests.Png(2, 2);

    private static readonly string LogoHash = Convert.ToHexStringLower(SHA256.HashData(Logo));

    private sealed record Scene(Guid Owner, Snugshelf.Core.Entities.Channel Rated, Snugshelf.Core.Entities.Channel Selected,
        Snugshelf.Core.Entities.Channel Stale, Guid Young, Guid NoLibrary, Guid NoClips, Guid NonMember, Guid Member);

    private static async Task<Scene> SceneAsync(LiveTvApiRig rig)
    {
        var seed = new ScheduleSeed();
        var movies = seed.Library(VideoTypeNames.Movies);
        var clips = seed.Library(VideoTypeNames.Clips);
        await rig.SaveAsync(seed);
        var owner = await rig.UserAsync(libraries: [movies.Id]);
        var young = await rig.UserAsync(maxAge: 12, libraries: [movies.Id, clips.Id]);
        var noLibrary = await rig.UserAsync(libraries: [clips.Id]);
        var noClips = await rig.UserAsync(libraries: [movies.Id]);
        var nonMember = await rig.UserAsync(libraries: [movies.Id, clips.Id]);
        var member = await rig.UserAsync(libraries: [movies.Id, clips.Id]);

        var channels = new ScheduleSeed();
        var rated = channels.Channel(owner, 1, ageRating: 16);
        var selected = channels.Channel(owner, 2);
        selected.Visibility = ChannelVisibility.Selected;
        var stale = channels.Channel(owner, 3);
        stale.RatingStale = true;
        await rig.SaveAsync(channels);
        foreach (var channel in new[] { rated, selected, stale })
            await UploadLogoAsync(rig, channel.Id);
        await using var lease = await rig.ContextAsync();
        lease.Db.ChannelLibraries.AddRange(
            new ChannelLibrary { ChannelId = rated.Id, LibraryId = movies.Id },
            new ChannelLibrary { ChannelId = rated.Id, LibraryId = clips.Id, IsClipLibrary = true });
        lease.Db.ChannelMembers.Add(new ChannelMember { ChannelId = selected.Id, UserId = member });
        await lease.Db.SaveChangesAsync(Ct);
        return new Scene(owner, rated, selected, stale, young, noLibrary, noClips, nonMember, member);
    }

    private static async Task UploadLogoAsync(LiveTvApiRig rig, Guid channelId)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/channels/{channelId}/logo")
        {
            Content = new ByteArrayContent(Logo) { Headers = { ContentType = new MediaTypeHeaderValue("image/png") } },
        };
        request.Headers.Authorization = TestAuth.Admin(rig.AdminId);
        var response = await rig.Host.Client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(LogoHash, (await rig.ChannelAsync(channelId)).LogoHash);
    }

    private static readonly string[] Endpoints =
    [
        "GET {0}", "GET {0}/schedule", "GET {0}/now", "PATCH {0}", "DELETE {0}", "POST {0}/reset", "PUT {0}/schedule", "PUT {0}/logo", "DELETE {0}/logo",
    ];

    private static async Task<string> BodyAsync(LiveTvApiRig rig, string endpoint, Guid channelId, Guid userId)
    {
        var parts = string.Format(System.Globalization.CultureInfo.InvariantCulture, endpoint, $"/api/v1/channels/{channelId}").Split(' ');
        var request = new HttpRequestMessage(new HttpMethod(parts[0]), parts[1])
        {
            Content = parts[0] switch
            {
                "PATCH" => System.Net.Http.Json.JsonContent.Create(new { version = 0, name = "x" }),
                "PUT" when parts[1].EndsWith("/logo", StringComparison.Ordinal) => new ByteArrayContent(LogoApiTests.Png(2, 2))
                {
                    Headers = { ContentType = new MediaTypeHeaderValue("image/png") },
                },
                "PUT" => System.Net.Http.Json.JsonContent.Create(new { blocks = Array.Empty<object>(), fillers = Array.Empty<object>(), version = 0 }),
                _ => null,
            },
        };
        request.Headers.Authorization = TestAuth.User(userId);
        var response = await rig.Host.Client.SendAsync(request, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{endpoint} for {userId}: {(int)response.StatusCode}");
        return Normalize(await response.Content.ReadAsStringAsync(Ct));
    }

    private static string Normalize(string body)
    {
        var node = JsonNode.Parse(body)!.AsObject();
        node.Remove("traceId");
        return node.ToJsonString();
    }

    private static async Task<HttpResponseMessage> AnonymousLogoAsync(LiveTvApiRig rig, Guid channelId, Guid signerId) =>
        await rig.Host.Client.GetAsync("/" + rig.Service<ChannelLogoFiles>().UrlFor(signerId, 0, channelId, LogoHash), Ct);

    private static async Task<string> HiddenLogoAsync(LiveTvApiRig rig, Guid channelId, Guid signerId)
    {
        var response = await AnonymousLogoAsync(rig, channelId, signerId);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        return Normalize(await response.Content.ReadAsStringAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Hidden_channels_answer_like_missing_ones_on_every_endpoint_and_are_left_out_of_list_and_guide(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var scene = await SceneAsync(rig);
        var missing = Guid.CreateVersion7();
        var hidden = new (Guid User, Snugshelf.Core.Entities.Channel Channel)[]
        {
            (scene.Young, scene.Rated), (scene.NoLibrary, scene.Rated), (scene.NonMember, scene.Selected), (scene.Member, scene.Stale),
        };

        foreach (var (user, channel) in hidden)
        {
            foreach (var endpoint in Endpoints)
                Assert.Equal(await BodyAsync(rig, endpoint, missing, user), await BodyAsync(rig, endpoint, channel.Id, user));
            Assert.Equal(HttpStatusCode.OK, (await AnonymousLogoAsync(rig, channel.Id, scene.Owner)).StatusCode);
            Assert.Equal(await HiddenLogoAsync(rig, missing, user), await HiddenLogoAsync(rig, channel.Id, user));
            var list = await rig.ReadAsync<List<ChannelSummary>>(await rig.SendAsync(HttpMethod.Get, "/channels", userId: user));
            Assert.DoesNotContain(channel.Id, list.Select(c => c.Id));
            var guide = await rig.ReadAsync<List<GuideChannel>>(await rig.SendAsync(HttpMethod.Get,
                $"/guide?from=2026-12-02T10:00:00Z&to=2026-12-02T12:00:00Z&channelIds={channel.Id}", userId: user));
            Assert.Empty(guide);
        }
        await using var lease = await rig.ContextAsync();
        Assert.Equal(3, lease.Db.Channels.Count());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Owner_admins_members_and_viewers_without_clip_access_see_the_channels_they_may(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var scene = await SceneAsync(rig);

        async Task<IReadOnlyList<int>> NumbersAsync(Guid? user) =>
            [.. (await rig.ReadAsync<List<ChannelSummary>>(await rig.SendAsync(HttpMethod.Get, "/channels", userId: user))).Select(c => c.Number)];

        Assert.Equal([1, 2, 3], await NumbersAsync(scene.Owner));
        Assert.Equal([1, 2, 3], await NumbersAsync(null));
        Assert.Equal([1, 2], await NumbersAsync(scene.Member));
        Assert.Equal([1], await NumbersAsync(scene.NoClips));
        Assert.Empty(await NumbersAsync(scene.Young));
        var guide = await rig.ReadAsync<List<GuideChannel>>(await rig.SendAsync(HttpMethod.Get,
            "/guide?from=2026-12-02T10:00:00Z&to=2026-12-02T12:00:00Z", userId: scene.NoClips));
        Assert.Equal([scene.Rated.Id], guide.Select(g => g.Id));

        var view = await rig.ReadAsync<ChannelView>(await rig.SendAsync(HttpMethod.Get, $"/channels/{scene.Rated.Id}", userId: scene.NoClips));
        Assert.False(view.CanEdit);
        Assert.StartsWith($"api/v1/channels/{scene.Rated.Id}/logo?v=", view.LogoUrl, StringComparison.Ordinal);
        var stale = await rig.ReadAsync<ChannelView>(await rig.SendAsync(HttpMethod.Get, $"/channels/{scene.Stale.Id}", userId: scene.Owner));
        Assert.True(stale.CanEdit);
        Assert.True(stale.RatingStale);

        foreach (var endpoint in new[] { "PATCH", "DELETE" })
        {
            var write = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(new HttpMethod(endpoint), $"/channels/{scene.Rated.Id}",
                endpoint == "PATCH" ? new { version = 0 } : null, scene.NoClips));
            Assert.Equal((HttpStatusCode.Forbidden, LiveTvErrors.EditForbidden, (string?)null), write);
        }
        var schedule = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Get, $"/channels/{scene.Rated.Id}/schedule", userId: scene.NoClips));
        Assert.Equal((HttpStatusCode.Forbidden, LiveTvErrors.EditForbidden, (string?)null), schedule);
    }
}
