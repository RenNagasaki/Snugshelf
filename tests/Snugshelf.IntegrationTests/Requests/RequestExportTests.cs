using Snugshelf.Core.Catalogue;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Requests;

/// <summary>Export part <c>requests</c> (D101, scope full) and the user deletion step of the requests (D146).</summary>
public sealed class RequestExportTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static MediaRequest Movie(Guid user, string title, DateTimeOffset createdAt) => new()
    {
        UserId = user, Kind = DiscoverKind.Movie, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = "603", Title = title, Year = 1999, Is4K = true,
        Status = MediaRequestStatus.Sent, ExternalEntryKey = "77", TargetSettings = """{"qualityProfileId":9,"rootFolderPath":"/movies4k"}""", CreatedAt = createdAt,
    };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Full_export_lists_own_requests_without_arr_internals(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var other = await host.AddUserAsync();
        await using (var db = await host.ContextAsync())
        {
            db.MediaRequests.Add(Movie(user, "The Matrix", T0));
            db.MediaRequests.Add(new MediaRequest
            {
                UserId = user, Kind = DiscoverKind.Show, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = "1399", AlternateIds = new Dictionary<string, string> { ["tvdb"] = "121361" }, Title = "Thrones", Seasons = [1, 2],
                Status = MediaRequestStatus.Declined, DecidedByUserId = host.AdminId, DecidedAt = T0.AddHours(2), DeclineReason = "no",
                CreatedAt = T0.AddHours(1),
            });
            db.MediaRequests.Add(Movie(other, "Foreign", T0));
            await db.SaveChangesAsync(Ct);
        }

        var full = await ExportAsync(host, user, "?scope=full");
        var history = await ExportAsync(host, user, "");

        Assert.False(history.ContainsKey("requests"));
        var requests = full["requests"]!.AsArray();
        Assert.Equal(2, requests.Count);
        var movie = requests[0]!.AsObject();
        Assert.Equal(["title", "kind", "catalogueId", "quality", "seasons", "status", "createdAt", "decidedAt"], movie.Select(p => p.Key));
        Assert.Equal(("The Matrix", "movie", "tmdb:603", "4k", "sent"),
            (movie["title"]!.GetValue<string>(), movie["kind"]!.GetValue<string>(), movie["catalogueId"]!.GetValue<string>(),
                movie["quality"]!.GetValue<string>(), movie["status"]!.GetValue<string>()));
        Assert.Null(movie["seasons"]);
        var show = requests[1]!.AsObject();
        Assert.Equal([1, 2], show["seasons"]!.AsArray().Select(s => s!.GetValue<int>()));
        Assert.Equal(("standard", "declined"), (show["quality"]!.GetValue<string>(), show["status"]!.GetValue<string>()));
        Assert.Equal(T0.AddHours(2), DateTimeOffset.Parse(show["decidedAt"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture));
        Assert.DoesNotContain("movies4k", full.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Foreign", full.ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_user_removes_their_requests_and_keeps_the_ones_they_decided(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var decider = await host.AddUserAsync(UserRole.Admin);
        var requester = await host.AddUserAsync();
        Guid decided;
        await using (var db = await host.ContextAsync())
        {
            var own = Movie(decider, "Own", T0);
            var other = Movie(requester, "Decided", T0);
            other.DecidedByUserId = decider;
            other.DecidedAt = T0.AddHours(1);
            db.MediaRequests.AddRange(own, other);
            await db.SaveChangesAsync(Ct);
            decided = other.Id;
        }

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/users/{decider}")).StatusCode);

        await using (var db = await host.ContextAsync())
        {
            var left = await db.MediaRequests.AsNoTracking().ToListAsync(Ct);
            var request = Assert.Single(left);
            Assert.Equal((decided, (Guid?)null, (DateTimeOffset?)T0.AddHours(1)), (request.Id, request.DecidedByUserId, request.DecidedAt));
        }
    }

    private static async Task<JsonObject> ExportAsync(ItemHost host, Guid user, string query)
    {
        using var response = await host.SendAsync(HttpMethod.Get, "/users/me/export" + query, userId: user);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        return JsonNode.Parse(text)!.AsObject();
    }
}
