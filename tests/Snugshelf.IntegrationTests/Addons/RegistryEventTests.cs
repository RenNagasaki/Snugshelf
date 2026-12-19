using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// Domain event subscriptions of the Full fixture (criterion "Registries"): <c>ItemPurged</c>, <c>LibraryDeleted</c> and
/// <c>UserDeleted</c> reach the addon once after the commit and never after a rollback (the rollback comes from the
/// fixture's own store callback); a throwing addon subscriber neither stops a core subscriber nor the stream of
/// later events. Both providers.
/// </summary>
public sealed class RegistryEventTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Last(JsonElement Value);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task ItemPurged_reaches_the_addon_once_after_the_commit_and_not_after_a_rollback(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Movie", removedAt: DateTimeOffset.UtcNow);

        await host.SwitchAsync("fail-purge");
        var rolledBack = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/items/{movie.Id}?purge=true"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(rolledBack.JobId, JobState.Failed);
        await host.SwitchAsync("fail-purge", on: false);
        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/items/{movie.Id}?purge=true"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(accepted.JobId);

        Assert.Equal(1, await host.WaitForCounterAsync("item-purged", 1));
        var last = await LastAsync(host, "item-purged");
        Assert.Equal((movie.Id, library.Id), (last.GetProperty("ItemIds")[0].GetGuid(), last.GetProperty("LibraryId").GetGuid()));
        Assert.Equal(1, (await host.CountersAsync())["item-purged"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task LibraryDeleted_reaches_the_addon_once_after_the_committed_deletion(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        await host.AddItemAsync(library.Id, VideoKinds.Movie, "Movie");

        await host.SwitchAsync("fail-purge");
        var rolledBack = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/libraries/{library.Id}"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(rolledBack.JobId, JobState.Failed);
        await host.SwitchAsync("fail-purge", on: false);
        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/libraries/{library.Id}"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(accepted.JobId);

        Assert.Equal(1, await host.WaitForCounterAsync("library-deleted", 1));
        Assert.Equal(library.Id, (await LastAsync(host, "library-deleted")).GetProperty("LibraryId").GetGuid());
        Assert.Equal(1, (await host.CountersAsync())["library-deleted"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task UserDeleted_reaches_the_addon_once_after_the_committed_deletion(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);
        var user = await host.AddUserAsync();

        await host.SwitchAsync("fail-user-deletion");
        var refused = await host.SendAsync(HttpMethod.Delete, $"/users/{user}");
        await host.SwitchAsync("fail-user-deletion", on: false);
        var deleted = await host.SendAsync(HttpMethod.Delete, $"/users/{user}");

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(1, await host.WaitForCounterAsync("user-deleted", 1));
        Assert.Equal(user, (await LastAsync(host, "user-deleted")).GetProperty("UserId").GetGuid());
        Assert.Equal(1, (await host.CountersAsync())["user-deleted"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_throwing_addon_subscriber_neither_stops_the_core_subscriber_nor_later_events(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);
        var core = new ConcurrentQueue<ItemPurged>();
        using var subscription = host.Host.Services.GetRequiredService<IEventBus>().Subscribe<ItemPurged>(core.Enqueue);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var first = await host.AddItemAsync(library.Id, VideoKinds.Movie, "First", removedAt: DateTimeOffset.UtcNow);
        var second = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Second", removedAt: DateTimeOffset.UtcNow);

        await host.SwitchAsync("throw-item-purged");
        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/items/{first.Id}?purge=true"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(accepted.JobId);
        var notice = await WaitForNoticeAsync(host, AddonErrors.HandlerFailed);
        await host.SwitchAsync("throw-item-purged", on: false);
        accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/items/{second.Id}?purge=true"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(accepted.JobId);

        Assert.Equal(1, await host.WaitForCounterAsync("item-purged", 1));
        Assert.Equal([first.Id, second.Id], core.SelectMany(e => e.ItemIds));
        Assert.Equal("org.example.full", notice.Scope);
        Assert.Contains("The Full fixture throws on item-purged by request.", notice.Message, StringComparison.Ordinal);
        Assert.Equal(second.Id, (await LastAsync(host, "item-purged")).GetProperty("ItemIds")[0].GetGuid());
    }

    /// <summary>The event the handler stored last; it writes it right after the counter, so this waits for it.</summary>
    private static async Task<JsonElement> LastAsync(ItemHost host, string name)
    {
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (true)
        {
            var response = await host.FullAsync(HttpMethod.Get, "store/global/last:" + name);
            if (response.StatusCode != HttpStatusCode.NotFound || DateTime.UtcNow > deadline)
                return (await host.ReadAsync<Last>(response)).Value;
            await Task.Delay(20, Ct);
        }
    }

    internal static async Task<AdminNotice> WaitForNoticeAsync(ItemHost host, string code)
    {
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (true)
        {
            await using var context = await host.ContextAsync();
            if (await context.AdminNotices.AsNoTracking().FirstOrDefaultAsync(n => n.Code == code, Ct) is { } notice)
                return notice;
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"No notice {code}\n{host.Host.Messages}");
            await Task.Delay(20, Ct);
        }
    }
}
