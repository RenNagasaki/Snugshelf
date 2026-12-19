using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Users;

namespace Snugshelf.IntegrationTests.Users;

/// <summary>
/// Request rights and quotas in the users API (D146): <c>PATCH /users/{id}</c> with validation and audit like
/// <c>canCreateChannels</c>, and the defaults of invite redemption and setup. Both providers.
/// </summary>
public sealed class UserRequestRightsTests(PostgresFixture postgres)
{
    private const string Password = "correct horse";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<string>> AuditsAsync(ItemHost host, Guid user)
    {
        await using var db = await host.ContextAsync();
        return [.. (await db.SecurityAudits.AsNoTracking()
                .Where(a => a.Kind == SecurityAuditKind.UserRestrictionsChanged && a.UserId == user)
                .Select(a => a.Detail).ToListAsync(Ct))
            .Select(d => JsonNode.Parse(d)!.ToJsonString())
            .Order(StringComparer.Ordinal)];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Patching_request_rights_and_quotas_round_trips_and_audits_from_and_to(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();

        var initial = await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Get, $"/users/{user}"));
        Assert.Equal((false, false, false, false, false, (RequestQuota?)null, (RequestQuota?)null),
            (initial.CanRequest, initial.CanRequest4K, initial.CanRequestAdvanced, initial.AutoApprove, initial.AutoApprove4K, initial.MovieQuota, initial.ShowQuota));

        var granted = await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Patch, $"/users/{user}",
            new { canRequest = true, canRequest4K = true, autoApprove = true, movieQuota = new { limit = 5, days = 30 } }));
        Assert.Equal((true, true, false, true, false, new RequestQuota(5, 30), (RequestQuota?)null),
            (granted.CanRequest, granted.CanRequest4K, granted.CanRequestAdvanced, granted.AutoApprove, granted.AutoApprove4K, granted.MovieQuota, granted.ShowQuota));

        // The same values again and an empty patch change nothing and write no audit row.
        await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Patch, $"/users/{user}", new { canRequest = true, movieQuota = new { limit = 5, days = 30 } }));
        await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Patch, $"/users/{user}", new { }));

        var moved = await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Patch, $"/users/{user}",
            new { canRequestAdvanced = true, autoApprove4K = true, canRequest4K = false, clearMovieQuota = true, showQuota = new { limit = 1000, days = 365 } }));
        Assert.Equal((true, false, true, true, true, (RequestQuota?)null, new RequestQuota(1000, 365)),
            (moved.CanRequest, moved.CanRequest4K, moved.CanRequestAdvanced, moved.AutoApprove, moved.AutoApprove4K, moved.MovieQuota, moved.ShowQuota));
        var stored = await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Get, $"/users/{user}"));
        Assert.Equal(moved, stored);
        await using (var db = await host.ContextAsync())
        {
            var row = await db.Users.AsNoTracking().SingleAsync(u => u.Id == user, Ct);
            Assert.Equal(((int?)null, (int?)null, (int?)1000, (int?)365), (row.MovieQuotaLimit, row.MovieQuotaDays, row.ShowQuotaLimit, row.ShowQuotaDays));
        }

        Assert.Equal(
            new[]
            {
                """{"canRequest":{"from":false,"to":true},"canRequest4K":{"from":false,"to":true},"autoApprove":{"from":false,"to":true},"movieQuota":{"from":null,"to":{"limit":5,"days":30}}}""",
                """{"canRequest4K":{"from":true,"to":false},"canRequestAdvanced":{"from":false,"to":true},"autoApprove4K":{"from":false,"to":true},"movieQuota":{"from":{"limit":5,"days":30},"to":null},"showQuota":{"from":null,"to":{"limit":1000,"days":365}}}""",
            }.Order(StringComparer.Ordinal),
            await AuditsAsync(host, user));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Invalid_quotas_and_rights_for_guests_are_refused(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var guest = await host.AddUserAsync();
        await using (var db = await host.ContextAsync())
        {
            (await db.Users.SingleAsync(u => u.Id == guest, Ct)).IsGuest = true;
            await db.SaveChangesAsync(Ct);
        }

        foreach (var invalid in new object[]
                 {
                     new { showQuota = new { limit = 0, days = 7 } },
                     new { showQuota = new { limit = 1001, days = 7 } },
                     new { movieQuota = new { limit = 3, days = 0 } },
                     new { movieQuota = new { limit = 3, days = 400 } },
                     new { movieQuota = new { limit = 3 } },
                     new { showQuota = new { limit = 3, days = 7 }, clearShowQuota = true },
                 })
        {
            var response = await host.SendAsync(HttpMethod.Patch, $"/users/{user}", invalid);
            Assert.Equal((HttpStatusCode.BadRequest, RequestErrors.QuotaInvalid), (response.StatusCode, await ItemHost.CodeAsync(response)));
        }
        foreach (var right in new object[] { new { canRequest = true }, new { autoApprove4K = true }, new { canRequestAdvanced = true, maxStreams = 2 } })
        {
            var response = await host.SendAsync(HttpMethod.Patch, $"/users/{guest}", right);
            Assert.Equal((HttpStatusCode.BadRequest, RequestErrors.GuestNoRequests), (response.StatusCode, await ItemHost.CodeAsync(response)));
        }
        var guestView = await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Patch, $"/users/{guest}", new { canRequest = false, maxStreams = 1 }));
        Assert.Equal((false, (int?)1), (guestView.CanRequest, guestView.MaxStreams));
        var unchanged = await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Get, $"/users/{user}"));
        Assert.Equal(((RequestQuota?)null, (RequestQuota?)null), (unchanged.MovieQuota, unchanged.ShowQuota));
        Assert.Empty(await AuditsAsync(host, user));

        // Boundaries are valid; clearShowQuota removes the quota again.
        var lowest = await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Patch, $"/users/{user}", new { showQuota = new { limit = 1, days = 1 } }));
        Assert.Equal(new RequestQuota(1, 1), lowest.ShowQuota);
        var cleared = await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Patch, $"/users/{user}", new { clearShowQuota = true }));
        Assert.Null(cleared.ShowQuota);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Redeemed_invites_get_can_request_unless_guest_and_the_first_admin_gets_it_at_setup(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        var token = (await File.ReadAllTextAsync(Path.Combine(host.Database.Root, "config", SetupTokenStore.FileName), Ct)).Trim();
        using (var setup = await host.Client.PostAsJsonAsync("/api/v1/setup", new { setupToken = token, username = "root", password = Password }, Ct))
            Assert.Equal(HttpStatusCode.Created, setup.StatusCode);
        var root = await host.LoginAsync("root", Password, Ct);

        foreach (var (name, isGuest) in new[] { ("carol", false), ("gina", true) })
        {
            InvitationCreated invitation;
            using (var invite = await host.SendJsonAsync(HttpMethod.Post, "/api/v1/users/invite", root.AccessToken, new { isGuest }, Ct))
                invitation = (await invite.Content.ReadFromJsonAsync<InvitationCreated>(AuthHost.Json, Ct))!;
            using var accept = await host.Client.PostAsJsonAsync("/api/v1/auth/invite", new { code = invitation.Code, username = name, password = Password }, Ct);
            Assert.Equal(HttpStatusCode.Created, accept.StatusCode);
        }

        await using var db = await host.DbAsync(Ct);
        var rights = await db.Users.AsNoTracking().Where(u => !u.IsSystem).OrderBy(u => u.Name)
            .Select(u => new { u.Name, u.Role, u.IsGuest, u.CanRequest, u.CanRequest4K, u.AutoApprove }).ToListAsync(Ct);
        Assert.Equal(
            [("carol", UserRole.User, false, true, false, false), ("gina", UserRole.User, true, false, false, false), ("root", UserRole.Admin, false, true, false, false)],
            rights.Select(r => (r.Name, r.Role, r.IsGuest, r.CanRequest, r.CanRequest4K, r.AutoApprove)));
    }
}
