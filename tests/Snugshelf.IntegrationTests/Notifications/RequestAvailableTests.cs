using Snugshelf.Core.Catalogue;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Notifications;
using Snugshelf.Core.Requests;
using Snugshelf.Data.Notifications;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Requests;
using Snugshelf.Metadata.Notifications;

namespace Snugshelf.IntegrationTests.Notifications;

/// <summary><c>request-available</c> (D155): the request sync's <c>Sent -> Available</c> reaches the requester once. Both providers.</summary>
public sealed class RequestAvailableTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Sent_to_available_notifies_the_requester_once_with_the_local_title_as_target(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        await rig.RadarrAsync();
        var movies = await rig.LibraryAsync(RequestRig.Movies);
        var user = await rig.UserAsync("jane", u => u.AutoApprove = true, movies);
        var request = await RequestRig.ReadAsync<RequestView>(await rig.CreateAsync(user, new { kind = "movie", catalogueId = "tmdb:603", is4K = false }));
        await rig.Sync.RunAsync(Ct);
        Assert.Equal(MediaRequestStatus.Sent, (await rig.RowAsync(request.Id)).Status);

        foreach (var movie in rig.Scenario("radarr.test").Movies)
            movie!["hasFile"] = true;
        var item = await rig.MovieItemAsync(movies, "603", (1920, 1080));
        rig.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, (await rig.Sync.RunAsync(Ct)).Available);
        var row = await WaitForRowAsync(rig, user);
        rig.Clock.Advance(TimeSpan.FromHours(2));
        await rig.Sync.RunAsync(Ct);

        Assert.Equal((NotificationKinds.RequestAvailable, $"request:{request.Id:D}:standard", (Guid?)item, (Guid?)movies, (DiscoverKind?)DiscoverKind.Movie, "tmdb", "603"),
            (row.Kind, row.DedupeKey, row.TargetItemId, row.TargetLibraryId, row.TargetKind, row.TargetCatalogueProvider, row.TargetCatalogueKey));
        await using var db = await rig.ContextAsync();
        Assert.Equal(1, await db.UserNotifications.CountAsync(Ct));
        var viewer = await rig.Running.Host.Services.GetRequiredService<IItemVisibilityCache>().GetViewerAsync(user, Ct);
        var page = await rig.Running.Host.Services.GetRequiredService<NotificationService>().ListAsync(viewer!, null, 30, Ct);
        Assert.Equal([("The Matrix", "standard", "tmdb:603")], page!.Items.Select(i => (i.Title!, i.Details["quality"], i.Target.CatalogueId?.ToString())));
        Assert.Equal("tmdb:603", request.CatalogueId.ToString());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_guest_or_a_user_without_the_right_hears_nothing_and_a_4k_requester_hears_4k(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var guest = await rig.UserAsync("guest", u => { u.IsGuest = true; u.CanRequest = false; });
        var revoked = await rig.UserAsync("revoked", u => u.CanRequest = false);
        var uhd = await rig.UserAsync("uhd", u => u.CanRequest4K = true);
        var notifier = rig.Running.Host.Services.GetRequiredService<RequestAvailableNotifier>();
        var guestRequest = await rig.AddRowAsync(guest, r => r.Status = MediaRequestStatus.Available);
        var revokedRequest = await rig.AddRowAsync(revoked, r => r.Status = MediaRequestStatus.Available);
        var uhdRequest = await rig.AddRowAsync(uhd, r => { r.Status = MediaRequestStatus.Available; r.Is4K = true; });

        Assert.False(await notifier.NotifyAsync(new RequestBecameAvailable(guestRequest.Id, guest, DiscoverKind.Movie, TransitionalCatalogue.Tmdb("1"), false), Ct));
        Assert.False(await notifier.NotifyAsync(new RequestBecameAvailable(revokedRequest.Id, revoked, DiscoverKind.Movie, TransitionalCatalogue.Tmdb("1"), false), Ct));
        Assert.True(await notifier.NotifyAsync(new RequestBecameAvailable(uhdRequest.Id, uhd, DiscoverKind.Movie, TransitionalCatalogue.Tmdb("1"), true), Ct));

        await using var db = await rig.ContextAsync();
        var row = await db.UserNotifications.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((uhd, $"request:{uhdRequest.Id:D}:4k", (Guid?)null), (row.UserId, row.DedupeKey, row.TargetItemId));
        Assert.Equal(JsonNode.Parse($$"""{"requestId":"{{uhdRequest.Id:D}}","is4K":true}""")!.ToJsonString(), JsonNode.Parse(row.PayloadJson)!.ToJsonString());
    }

    private static async Task<UserNotification> WaitForRowAsync(RequestRig rig, Guid user)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            await using var db = await rig.ContextAsync();
            if (await db.UserNotifications.AsNoTracking().SingleOrDefaultAsync(n => n.UserId == user, Ct) is { } row)
                return row;
            if (DateTime.UtcNow > deadline)
                Assert.Fail("No notification after 30 s");
            await Task.Delay(20, Ct);
        }
    }
}
