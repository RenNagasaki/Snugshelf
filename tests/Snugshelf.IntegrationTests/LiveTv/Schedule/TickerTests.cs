using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Streaming.LiveTv.Schedule.Jobs;

namespace Snugshelf.IntegrationTests.LiveTv.Schedule;

/// <summary>
/// <see cref="ChannelScheduleTicker"/> (plan <c>m6-schedule</c> T7, load model): <c>Extend</c> only for channels whose
/// materialized end lies before <c>now + HorizonHours - 1 h</c>, every channel on the first round after the start. The
/// requests are recorded per call, so a round's set is exact. Both providers.
/// </summary>
public sealed class TickerTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class RecordingRequests : IChannelScheduleRequests
    {
        public ConcurrentQueue<IReadOnlyList<ChannelScheduleRequest>> Calls { get; } = new();

        public Task RequestAsync(IReadOnlyCollection<ChannelScheduleRequest> requests, CancellationToken cancellationToken)
        {
            Calls.Enqueue([.. requests]);
            return Task.CompletedTask;
        }
    }

    private sealed record Scene(Guid Empty, Guid Below, Guid AtEdge, Guid Above);

    /// <summary>Four channels: without programs, ending 1 ms before the edge, exactly at it, and an hour above it.</summary>
    private static async Task<Scene> SeedAsync(ItemHost host, DateTimeOffset edge)
    {
        var scene = new ScheduleScene();
        var channels = Enumerable.Range(0, 4).Select(_ => scene.Channel(host.AdminId, Now)).ToArray();
        await using var db = await host.ContextAsync();
        await scene.SaveAsync(db);
        var ends = new[] { edge.AddMilliseconds(-1), edge, edge.AddHours(1) };
        for (var i = 0; i < ends.Length; i++)
        {
            db.ChannelPrograms.Add(new ChannelProgram
            {
                ChannelId = channels[i + 1].Id, StartsAt = Now, EndsAt = ends[i], Role = ProgramRole.Fallback, GroupId = 1, Title = "",
            });
        }
        await db.SaveChangesAsync(Ct);
        return new Scene(channels[0].Id, channels[1].Id, channels[2].Id, channels[3].Id);
    }

    private static async Task<(ItemHost Host, FakeTimeProvider Clock, RecordingRequests Requests)> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var clock = new FakeTimeProvider(Now);
        var requests = new RecordingRequests();
        var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            s.AddSingleton<TimeProvider>(clock);
            s.AddSingleton<IChannelScheduleRequests>(requests);
        });
        return (host, clock, requests);
    }

    private static List<ChannelScheduleRequest> Extend(params Guid[] channels) =>
        [.. channels.Order().Select(id => new ChannelScheduleRequest(id, ChannelScheduleOperation.Extend))];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_round_requests_extend_below_the_hysteresis_edge_and_the_first_round_requests_every_channel(DatabaseKind kind)
    {
        var (host, _, requests) = await StartAsync(kind, postgres);
        await using var lease = host;
        var settings = host.Host.Services.GetRequiredService<SnugshelfSettings>();
        Assert.Equal(48, settings.LiveTv.HorizonHours);
        var scene = await SeedAsync(host, Now.AddHours(47));
        var ticker = host.Host.Services.GetRequiredService<ChannelScheduleTicker>();

        var round = await ticker.RoundAsync(settings, firstRound: false, Ct);
        var first = await ticker.RoundAsync(settings, firstRound: true, Ct);

        Assert.Equal(new[] { scene.Empty, scene.Below }.Order(), round);
        Assert.Equal(new[] { scene.Empty, scene.Below, scene.AtEdge, scene.Above }.Order(), first);
        Assert.Equal([Extend(scene.Empty, scene.Below), Extend(scene.Empty, scene.Below, scene.AtEdge, scene.Above)], requests.Calls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_timer_runs_a_first_round_for_every_channel_a_minute_after_the_start_and_later_rounds_only_for_due_ones(DatabaseKind kind)
    {
        var (host, clock, requests) = await StartAsync(kind, postgres);
        await using var lease = host;
        var scene = await SeedAsync(host, Now.AddHours(47));

        clock.Advance(ChannelScheduleTicker.Interval);
        await WaitForCallsAsync(requests, 1);
        clock.Advance(ChannelScheduleTicker.Interval);
        await WaitForCallsAsync(requests, 2);

        Assert.Equal([Extend(scene.Empty, scene.Below, scene.AtEdge, scene.Above), Extend(scene.Empty, scene.Below, scene.AtEdge)], requests.Calls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_channel_with_a_disabled_owner_gets_no_request_in_any_round_until_the_owner_is_enabled_again(DatabaseKind kind)
    {
        var (host, _, requests) = await StartAsync(kind, postgres);
        await using var lease = host;
        var settings = host.Host.Services.GetRequiredService<SnugshelfSettings>();
        var ownerId = await host.AddUserAsync();
        var scene = new ScheduleScene();
        var active = scene.Channel(host.AdminId, Now);
        var orphaned = scene.Channel(ownerId, Now);
        await using (var db = await host.ContextAsync())
        {
            await scene.SaveAsync(db);
            await db.Users.Where(u => u.Id == ownerId).ExecuteUpdateAsync(u => u.SetProperty(x => x.Disabled, true), Ct);
        }
        var ticker = host.Host.Services.GetRequiredService<ChannelScheduleTicker>();

        var rounds = new List<IReadOnlyList<Guid>?>
        {
            await ticker.RoundAsync(settings, firstRound: true, Ct),
            await ticker.RoundAsync(settings, firstRound: false, Ct),
            await ticker.RoundAsync(settings, firstRound: false, Ct),
        };
        await using (var db = await host.ContextAsync())
            await db.Users.Where(u => u.Id == ownerId).ExecuteUpdateAsync(u => u.SetProperty(x => x.Disabled, false), Ct);
        var enabled = await ticker.RoundAsync(settings, firstRound: false, Ct);

        Assert.All(rounds, round => Assert.Equal([active.Id], round));
        Assert.Equal(new[] { active.Id, orphaned.Id }.Order(), enabled);
        Assert.Equal([Extend(active.Id), Extend(active.Id), Extend(active.Id), Extend(active.Id, orphaned.Id)], requests.Calls);
    }

    private static async Task WaitForCallsAsync(RecordingRequests requests, int count)
    {
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (requests.Calls.Count < count)
        {
            Assert.True(DateTime.UtcNow < deadline, $"{count} ticker rounds expected, {requests.Calls.Count} seen");
            await Task.Delay(20, Ct);
        }
    }
}
