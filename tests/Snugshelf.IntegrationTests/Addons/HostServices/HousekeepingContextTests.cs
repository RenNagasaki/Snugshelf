using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;

namespace Snugshelf.IntegrationTests.Addons.HostServices;

/// <summary>
/// The feed states and notifications a housekeeping step gets (work package m8-addon-host-services scope 7): they work in the
/// job's transaction, a failing step leaves nothing, and they end with the call. Both providers.
/// </summary>
public sealed class HousekeepingContextTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset T0 = HostServiceCase.Start;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ItemHost> StartAsync(DatabaseKind kind)
    {
        var host = await HostServiceCase.StartAsync(postgres, kind, new FakeTimeProvider(T0));
        var user = await host.AddUserAsync();
        var old = T0 - HostServiceCaseAddon.MaxStateAge - TimeSpan.FromDays(1);
        await using var db = await host.ContextAsync();
        foreach (var (id, addon, at) in new[]
        {
            ("old1", HostServiceCase.Id, old), ("old2", HostServiceCase.Id, old), ("old3", HostServiceCase.Id, old), ("fresh", HostServiceCase.Id, T0),
            ("foreign", HostServiceCase.Neighbour, old),
        })
        {
            db.FeedEntryStates.Add(new FeedEntryState { UserId = user, SourceKind = addon, ExternalId = id, UpdatedAt = at });
        }
        foreach (var (dedupe, addon) in new[] { ("old:1", HostServiceCase.Id), ("new:1", HostServiceCase.Id), ("old:foreign", HostServiceCase.Neighbour) })
            db.UserNotifications.Add(new UserNotification { UserId = user, Kind = addon + ":" + HostServiceCaseAddon.Kind, DedupeKey = dedupe, CreatedAt = T0 });
        await db.SaveChangesAsync(Ct);
        return host;
    }

    private static async Task RunAsync(ItemHost host, JobState expected)
    {
        var job = await host.Host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync(new JobRequest(JobKinds.Housekeeping), Ct);
        await host.WaitForJobAsync(job.JobId, expected);
    }

    private static async Task<(List<string> States, List<string> Notifications)> LeftAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        return ([.. (await db.FeedEntryStates.Select(s => s.ExternalId).ToListAsync(Ct)).Order(StringComparer.Ordinal)],
            [.. (await db.UserNotifications.Select(n => n.DedupeKey).ToListAsync(Ct)).Order(StringComparer.Ordinal)]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_step_deletes_old_states_and_a_notification_and_its_services_end_with_the_call(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);

        await RunAsync(host, JobState.Succeeded);
        var (states, notifications) = await LeftAsync(host);

        Assert.Equal(["foreign", "fresh"], states);
        Assert.Equal(["new:1", "old:foreign"], notifications);
        Assert.Equal("refused", await HostServiceCase.StoredAsync<string>(host, HostServiceCaseAddon.PublishOutcome));
        // The second call of the step (the first batch was full) tried the services of the first one.
        Assert.Equal("refused refused refused", await HostServiceCase.StoredAsync<string>(host, HostServiceCaseAddon.EndedOutcome));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_step_that_fails_after_its_deletes_loses_only_the_batch_of_that_call(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        await AddonFixtures.WriteGlobalAsync(host.Db, HostServiceCase.Id, HostServiceCaseAddon.FailSwitch, "true");

        await RunAsync(host, JobState.Failed);
        var (states, notifications) = await LeftAsync(host);

        Assert.Equal(["foreign", "fresh"], states.Where(s => !s.StartsWith("old", StringComparison.Ordinal)));
        Assert.Single(states, s => s.StartsWith("old", StringComparison.Ordinal));
        Assert.Equal(["new:1", "old:1", "old:foreign"], notifications);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failing_step_leaves_its_notice_once_the_transaction_of_the_job_ended(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind);
        await AddonFixtures.WriteGlobalAsync(host.Db, HostServiceCase.Id, HostServiceCaseAddon.FailSwitch, "true");

        await RunAsync(host, JobState.Failed);
        var notice = await RegistryEventTests.WaitForNoticeAsync(host, AddonErrors.HandlerFailed);

        Assert.Equal((HostServiceCase.Id, 1), (notice.Scope, notice.Count));
        Assert.Contains("housekeeping step sweep: InvalidOperationException: sweep fails on request", notice.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Could not raise the failure notice", host.Host.Messages, StringComparison.Ordinal);
    }
}
