using System.Net;
using System.Text.Json;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.LiveTv.Play;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.LiveTv.Stitch.StitchKit;

namespace Snugshelf.IntegrationTests.LiveTv.Stitch;

/// <summary>
/// <c>POST /channels/{id}/play</c> in client stitching (plan <c>m6-stitch</c>, D-5) with the real handler: the answer at
/// <c>Epoch + 7 s</c>, profile errors, limits, item-less programs and the null-decision rule of wave 0e. The rig runs with
/// <c>LiveTv:PreloadLeadSeconds</c> = 12 (default 10). Both providers; skipped without ffmpeg (<see cref="LivePlayRig"/>).
/// </summary>
public sealed class StitchPlayTests(PostgresFixture postgres)
{
    private const int Lead = 12;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly object Body = new { mode = "clientStitching", deviceProfile = Profiles.Browser };

    private Task<LivePlayRig> StartAsync(DatabaseKind kind) =>
        LivePlayRig.StartAsync(kind, postgres, null, ("LiveTv:PreloadLeadSeconds", Lead.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Play_at_epoch_plus_7_s_decides_movie_a_at_the_planned_offset_with_the_configured_lead(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        await rig.AdvanceClockToAsync(rig.Epoch.AddSeconds(7));

        using var response = await rig.PlayAsync(Body);
        var answer = await OkAsync<ChannelPlayResponse>(response);

        Assert.Equal(LiveTvPlayback.ClientStitching, answer.Mode);
        Assert.Null(answer.Live);
        var stitch = answer.Stitch!;
        Assert.Equal((rig.Movies[0].ItemId, 7_000L, Lead), (stitch.Now.Program.ItemId!.Value, stitch.Now.OffsetMs, stitch.PreloadLeadSeconds));
        Assert.Equal(70_000_000L, stitch.Decision!.StartPositionTicks);
        var row = await SessionAsync(rig.Host, stitch.Decision.SessionId);
        Assert.Equal((rig.Movies[0].ItemId, (Guid?)rig.ChannelId, PlaybackSessionRole.Normal, 70_000_000L),
            (row.ItemId, row.ChannelId, row.Role, row.PositionTicks));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_missing_or_invalid_device_profile_answers_400_also_for_an_item_less_program(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        var itemLess = await CreateChannelAsync(rig.Host, rig.Admin);
        var missing = new { mode = "clientStitching" };
        var invalid = new { mode = "clientStitching", deviceProfile = new { containers = new[] { "nope" } } };

        var answers = new List<(HttpStatusCode, string?)>();
        foreach (var channel in new[] { rig.ChannelId, itemLess })
        {
            foreach (var body in new object[] { missing, invalid })
            {
                using var response = await PlayAsync(rig.Host, rig.Admin, channel, body);
                answers.Add(await ProblemAsync(response));
            }
        }

        Assert.Equal(Enumerable.Repeat((HttpStatusCode.BadRequest, (string?)PlaybackErrors.ProfileInvalid), 4), answers);
        Assert.Equal(0, await SessionCountAsync(rig.Host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Max_streams_with_an_active_session_on_another_device_answers_429_limit_reached(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        var otherDevice = await PlaybackHarness.NewDeviceAsync(rig.Host, "second", Ct);
        await DecideOkAsync(rig.Host, otherDevice, rig.Movies[1].ItemId, channelId: null);
        await SetMaxStreamsAsync(rig.Host, rig.Admin, rig.Second.UserId, 1);

        using var response = await rig.PlayAsync(Body, rig.Second);

        Assert.Equal((HttpStatusCode.TooManyRequests, (string?)PlaybackErrors.LimitReached), await ProblemAsync(response));
        Assert.Equal(1, await SessionCountAsync(rig.Host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_item_less_program_answers_200_with_a_null_decision_and_opens_no_session(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        var itemLess = await CreateChannelAsync(rig.Host, rig.Admin);

        using var response = await PlayAsync(rig.Host, rig.Admin, itemLess, Body);

        var stitch = await StitchJsonAsync(response);
        Assert.Equal(JsonValueKind.Null, stitch.GetProperty("now").GetProperty("program").GetProperty("itemId").ValueKind);
        Assert.Equal(JsonValueKind.Null, stitch.GetProperty("decision").ValueKind);
        Assert.Equal(Lead, stitch.GetProperty("preloadLeadSeconds").GetInt32());
        Assert.Equal(0, await SessionCountAsync(rig.Host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_removed_item_of_the_program_answers_200_with_its_item_and_a_null_decision_and_opens_no_session(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        await rig.AdvanceClockToAsync(rig.Epoch.AddSeconds(7));
        await RemoveItemAsync(rig.Host, rig.Movies[0].ItemId, rig.Clock.GetUtcNow());

        using var response = await rig.PlayAsync(Body);

        var stitch = await StitchJsonAsync(response);
        Assert.Equal(rig.Movies[0].ItemId, stitch.GetProperty("now").GetProperty("program").GetProperty("itemId").GetGuid());
        Assert.Equal(JsonValueKind.Null, stitch.GetProperty("decision").ValueKind);
        Assert.Equal(0, await SessionCountAsync(rig.Host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_item_without_a_playable_file_answers_200_with_a_null_decision_and_opens_no_session(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        await rig.AdvanceClockToAsync(rig.Epoch.AddSeconds(7));
        await MarkFilesMissingAsync(rig.Host, rig.Movies[0].VersionId, rig.Clock.GetUtcNow());
        using (var decide = await DecideAsync(rig.Host, rig.Admin, rig.Movies[0].ItemId, rig.ChannelId))
            Assert.Equal((HttpStatusCode.Conflict, (string?)PlaybackErrors.NotPlayable), await ProblemAsync(decide));

        using var response = await rig.PlayAsync(Body);

        var stitch = await StitchJsonAsync(response);
        Assert.Equal(rig.Movies[0].ItemId, stitch.GetProperty("now").GetProperty("program").GetProperty("itemId").GetGuid());
        Assert.Equal(JsonValueKind.Null, stitch.GetProperty("decision").ValueKind);
        Assert.Equal(0, await SessionCountAsync(rig.Host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_hidden_channel_answers_404_channel_not_found(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        var hidden = await CreateHiddenChannelAsync(rig.Host, rig.Admin);

        using var response = await PlayAsync(rig.Host, rig.Second, hidden, Body);

        Assert.Equal((HttpStatusCode.NotFound, (string?)LiveTvErrors.ChannelNotFound), await ProblemAsync(response));
    }

    private static async Task<JsonElement> StitchJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        var root = JsonDocument.Parse(text).RootElement;
        Assert.Equal("clientStitching", root.GetProperty("mode").GetString());
        var stitch = root.GetProperty("stitch");
        Assert.True(stitch.TryGetProperty("decision", out _), text);
        return stitch;
    }
}
