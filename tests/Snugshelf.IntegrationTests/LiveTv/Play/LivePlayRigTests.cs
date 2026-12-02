using System.Net;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.LiveTv.Play;

/// <summary>
/// Smoke tests of <see cref="LivePlayRig"/> (M6 wave 0d, work package Scope 6): the program at the start time plays a
/// generated file and <c>now</c> answers through HTTP, the clock moves programs forward, the filler clip stays out of the
/// second user's view while the channel does not. Both providers; skipped without ffmpeg.
/// </summary>
public sealed class LivePlayRigTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_program_at_the_start_plays_a_generated_file_and_now_answers_through_http(DatabaseKind kind)
    {
        await using var rig = await LivePlayRig.StartAsync(kind, postgres);
        var now = rig.Clock.GetUtcNow();

        var program = await rig.ProgramAtAsync(now);
        var answer = await rig.NowAsync();
        var second = await rig.NowAsync(rig.Second);

        Assert.NotNull(program);
        Assert.Equal(ProgramRole.Content, program.Role);
        Assert.Equal(rig.Movies[0].ItemId, program.ItemId);
        Assert.Equal(rig.Movies[0].VersionId, program.MediaVersionId);
        Assert.Equal(rig.Epoch, program.StartsAt);
        Assert.Equal(rig.Epoch.AddSeconds(20), program.EndsAt);
        Assert.True(File.Exists(rig.Movies[0].Path), rig.Movies[0].Path);
        Assert.Equal(program.Id, answer.Program.Id);
        Assert.Equal((long)(now - rig.Epoch).TotalMilliseconds, answer.OffsetMs);
        Assert.Equal(ProgramRole.PostRoll, answer.Next!.Role);
        Assert.Equal(rig.Clip.ItemId, answer.Next.ItemId);
        Assert.Equal(rig.Epoch.AddSeconds(20), answer.Next.StartsAt);
        Assert.Equal(program.Id, second.Program.Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Advancing_the_clock_to_a_program_end_makes_the_next_program_current(DatabaseKind kind)
    {
        await using var rig = await LivePlayRig.StartAsync(kind, postgres);
        var first = (await rig.ProgramAtAsync(rig.Clock.GetUtcNow()))!;

        await rig.AdvanceClockToAsync(first.EndsAt);
        var clip = (await rig.ProgramAtAsync(rig.Clock.GetUtcNow()))!;
        await rig.AdvanceClockToAsync(clip.EndsAt);
        var movie = (await rig.ProgramAtAsync(rig.Clock.GetUtcNow()))!;
        var later = rig.Clock.GetUtcNow().AddMinutes(20);
        await rig.AdvanceClockToAsync(later);
        var afterJump = await rig.NowAsync(rig.Second);

        Assert.Equal((first.EndsAt, ProgramRole.PostRoll, rig.Clip.ItemId), (clip.StartsAt, clip.Role, clip.ItemId));
        Assert.Equal(first.EndsAt.AddSeconds(3), clip.EndsAt);
        Assert.Equal((clip.EndsAt, ProgramRole.Content, rig.Movies[1].ItemId), (movie.StartsAt, movie.Role, movie.ItemId));
        Assert.Equal(clip.EndsAt.AddSeconds(30), movie.EndsAt);
        Assert.Equal((await rig.ProgramAtAsync(later))!.Id, afterJump.Program.Id);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => rig.AdvanceClockToAsync(later.AddSeconds(-1)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_filler_clip_library_is_hidden_from_the_second_user_who_still_sees_the_channel(DatabaseKind kind)
    {
        await using var rig = await LivePlayRig.StartAsync(kind, postgres);

        using var clipAsSecond = await rig.Host.SendAsync(HttpMethod.Get, $"/api/v1/items/{rig.Clip.ItemId}", rig.Second.AccessToken, Ct);
        using var clipAsAdmin = await rig.Host.SendAsync(HttpMethod.Get, $"/api/v1/items/{rig.Clip.ItemId}", rig.Admin.AccessToken, Ct);
        using var movieAsSecond = await rig.Host.SendAsync(HttpMethod.Get, $"/api/v1/items/{rig.Movies[0].ItemId}", rig.Second.AccessToken, Ct);
        using var channelAsSecond = await rig.Host.SendAsync(HttpMethod.Get, $"/api/v1/channels/{rig.ChannelId}", rig.Second.AccessToken, Ct);

        Assert.Equal(HttpStatusCode.NotFound, clipAsSecond.StatusCode);
        Assert.Equal(HttpStatusCode.OK, clipAsAdmin.StatusCode);
        Assert.Equal(HttpStatusCode.OK, movieAsSecond.StatusCode);
        Assert.Equal(HttpStatusCode.OK, channelAsSecond.StatusCode);
        Assert.Contains((await rig.ProgramsAsync()).Take(2), p => p.ItemId == rig.Clip.ItemId);
    }
}
