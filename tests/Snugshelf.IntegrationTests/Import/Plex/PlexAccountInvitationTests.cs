using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Avatars;
using Snugshelf.Core.Entities;
using Snugshelf.Import;
using Snugshelf.Import.Plex;
using Snugshelf.Import.Tests.Plex;
using Snugshelf.IntegrationTests.Avatars;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Users;

namespace Snugshelf.IntegrationTests.Import.Plex;

/// <summary>
/// "Invite as new user" from a Plex account (D155 (o)): the invitation carries name, picture and account, the preview shows
/// only the preset, the redemption creates the user, copies the picture and maps the account unless an admin mapped it first.
/// </summary>
public sealed class PlexAccountInvitationTests(PostgresFixture postgres)
{
    private const string Password = "correct horse battery staple 42";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PlexScenario Scenario()
    {
        var scenario = new PlexScenario();
        var s = scenario.Server;
        s.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "api/v2/user"
            ? new PlexResponse(HttpStatusCode.OK, """{"id":1,"uuid":"owner-uuid","title":"Besitzer"}""") : null);
        s.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "api/v2/friends"
            ? new PlexResponse(HttpStatusCode.OK, """[{"id":1002,"uuid":"friend-uuid","title":"Freundin Plex","thumb":"https://plex.tv/users/friend/avatar.png"}]""") : null);
        s.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "users/friend/avatar.png"
            ? new PlexResponse(HttpStatusCode.OK, Convert.ToBase64String(AvatarFixtures.Png), "image/png") : null);
        return scenario;
    }

    private static async Task<(ItemHost Host, Guid SourceId)> StartAsync(DatabaseKind kind, PostgresFixture postgres, PlexScenario scenario)
    {
        var host = await ItemHost.StartAsync(kind, postgres, s =>
            s.AddHttpClient(PlexSource.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new Base64Images(scenario.Server.CreateHandler())));
        var source = await host.ReadAsync<ImportSourceView>(await host.SendAsync(HttpMethod.Post, "/import/sources",
            new ImportSourceCreate(PlexSource.Type, "Plex", PlexFakeServer.Url.ToString(), PlexScenario.OwnerToken)), HttpStatusCode.Created);
        return (host, source.Id);
    }

    private static async Task<InvitationCreated> InviteAsync(ItemHost host, Guid sourceId, string account) =>
        await host.ReadAsync<InvitationCreated>(await host.SendAsync(HttpMethod.Post, $"/import/sources/{sourceId}/accounts/{account}/invite"), HttpStatusCode.Created);

    private static async Task<ImportAccountView> AccountAsync(ItemHost host, Guid sourceId, string account) =>
        (await host.ReadAsync<List<ImportAccountView>>(await host.SendAsync(HttpMethod.Get, $"/import/sources/{sourceId}/accounts")))
            .Single(a => a.SourceAccountKey == account);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_invitation_carries_the_account_and_the_redemption_creates_the_mapped_user_with_the_picture(DatabaseKind kind)
    {
        var (host, sourceId) = await StartAsync(kind, postgres, Scenario());
        await using var _ = host;

        var invitation = await InviteAsync(host, sourceId, "1002");

        Assert.Equal("user", invitation.Role);
        string presetFile;
        await using (var db = await host.ContextAsync())
        {
            var row = await db.Invitations.AsNoTracking().SingleAsync(i => i.Id == invitation.Id, Ct);
            Assert.Equal(("Freundin Plex", sourceId, "1002"), (row.PresetName, row.ImportSourceId, row.SourceAccountKey));
            presetFile = Assert.IsType<string>(row.PresetAvatarFile);
            Assert.StartsWith($"invite-{invitation.Id}-", presetFile, StringComparison.Ordinal);
        }
        var pending = await AccountAsync(host, sourceId, "1002");
        Assert.Equal((ImportInvitationState.Pending, invitation.ExpiresAt.ToUnixTimeSeconds()), (pending.Invitation, pending.InvitationExpiresAt!.Value.ToUnixTimeSeconds()));
        Assert.Equal(ImportInvitationState.None, (await AccountAsync(host, sourceId, "1001")).Invitation);

        using (var preview = await host.Client.PostAsJsonAsync("/api/v1/auth/invite/preview", new { code = invitation.Code }, Ct))
        {
            var body = await host.ReadAsync<JsonObject>(preview);
            Assert.Equal(["hasAvatar", "presetName"], body.Select(p => p.Key).Order(StringComparer.Ordinal));
            Assert.Equal("Freundin Plex", (string?)body["presetName"]);
            Assert.True((bool)body["hasAvatar"]!);
        }

        using (var redeem = await host.Client.PostAsJsonAsync("/api/v1/auth/invite", new { code = invitation.Code, username = "Freundin", password = Password }, Ct))
            Assert.Equal(HttpStatusCode.Created, redeem.StatusCode);

        await using (var db = await host.ContextAsync())
        {
            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Name == "Freundin", Ct);
            Assert.StartsWith($"user-{user.Id}-", user.AvatarFile, StringComparison.Ordinal);
            var map = await db.ImportAccountMaps.AsNoTracking().SingleAsync(m => m.ImportSourceId == sourceId && m.SourceAccountKey == "1002", Ct);
            Assert.Equal(user.Id, map.UserId);
            Assert.Null((await db.Invitations.AsNoTracking().SingleAsync(i => i.Id == invitation.Id, Ct)).PresetAvatarFile);
        }
        var avatars = host.Host.Services.GetRequiredService<IAvatarStore>();
        Assert.Null(avatars.Resolve(presetFile));
        var mapped = await AccountAsync(host, sourceId, "1002");
        Assert.Equal((true, ImportInvitationState.None), (mapped.Mapped, mapped.Invitation));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_mapping_set_by_hand_meanwhile_is_kept_on_redemption(DatabaseKind kind)
    {
        var (host, sourceId) = await StartAsync(kind, postgres, Scenario());
        await using var _ = host;
        var invitation = await InviteAsync(host, sourceId, "1002");
        var other = await host.AddUserAsync();
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/import/sources/{sourceId}/accounts",
            new { accounts = new[] { new { sourceAccountKey = "1002", userId = (Guid?)other } } })).StatusCode);

        using (var redeem = await host.Client.PostAsJsonAsync("/api/v1/auth/invite", new { code = invitation.Code, username = "Neu", password = Password }, Ct))
            Assert.Equal(HttpStatusCode.Created, redeem.StatusCode);

        await using var db = await host.ContextAsync();
        Assert.Equal(other, (await db.ImportAccountMaps.AsNoTracking().SingleAsync(m => m.ImportSourceId == sourceId && m.SourceAccountKey == "1002", Ct)).UserId);
        Assert.True(await db.Users.AnyAsync(u => u.Name == "Neu", Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_invitation_from_a_skipped_account_replaces_the_skip_on_redemption(DatabaseKind kind)
    {
        var (host, sourceId) = await StartAsync(kind, postgres, Scenario());
        await using var _ = host;
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/import/sources/{sourceId}/accounts",
            new { accounts = new[] { new { sourceAccountKey = "1002", userId = (Guid?)null } } })).StatusCode);
        await using (var db = await host.ContextAsync())
            Assert.Null((await db.ImportAccountMaps.AsNoTracking().SingleAsync(m => m.ImportSourceId == sourceId && m.SourceAccountKey == "1002", Ct)).UserId);

        var invitation = await InviteAsync(host, sourceId, "1002");
        using (var redeem = await host.Client.PostAsJsonAsync("/api/v1/auth/invite", new { code = invitation.Code, username = "Wieder", password = Password }, Ct))
            Assert.Equal(HttpStatusCode.Created, redeem.StatusCode);

        await using var after = await host.ContextAsync();
        var user = await after.Users.AsNoTracking().SingleAsync(u => u.Name == "Wieder", Ct);
        var map = await after.ImportAccountMaps.AsNoTracking().SingleAsync(m => m.ImportSourceId == sourceId && m.SourceAccountKey == "1002", Ct);
        Assert.Equal(user.Id, map.UserId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_expired_invitation_shows_as_expired_and_its_preview_is_refused(DatabaseKind kind)
    {
        var (host, sourceId) = await StartAsync(kind, postgres, Scenario());
        await using var _ = host;
        var invitation = await InviteAsync(host, sourceId, "1002");
        await using (var db = await host.ContextAsync())
        {
            await db.Invitations.Where(i => i.Id == invitation.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)), Ct);
        }

        Assert.Equal(ImportInvitationState.Expired, (await AccountAsync(host, sourceId, "1002")).Invitation);
        using var preview = await host.Client.PostAsJsonAsync("/api/v1/auth/invite/preview", new { code = invitation.Code }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, preview.StatusCode);
        Assert.Equal("auth.code_invalid", await ItemHost.CodeAsync(preview));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_mapped_or_unknown_account_cannot_be_invited(DatabaseKind kind)
    {
        var (host, sourceId) = await StartAsync(kind, postgres, Scenario());
        await using var _ = host;
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/import/sources/{sourceId}/accounts",
            new { accounts = new[] { new { sourceAccountKey = "1", userId = (Guid?)host.AdminId } } })).StatusCode);

        using var mapped = await host.SendAsync(HttpMethod.Post, $"/import/sources/{sourceId}/accounts/1/invite");
        using var unknown = await host.SendAsync(HttpMethod.Post, $"/import/sources/{sourceId}/accounts/4711/invite");

        Assert.Equal((HttpStatusCode.Conflict, ImportErrors.AccountMapped), (mapped.StatusCode, await ItemHost.CodeAsync(mapped)));
        Assert.Equal((HttpStatusCode.NotFound, ImportErrors.AccountNotFound), (unknown.StatusCode, await ItemHost.CodeAsync(unknown)));
        await using var db = await host.ContextAsync();
        Assert.False(await db.Invitations.AnyAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_account_without_a_picture_is_invited_with_its_name_only(DatabaseKind kind)
    {
        var (host, sourceId) = await StartAsync(kind, postgres, Scenario());
        await using var _ = host;

        var invitation = await InviteAsync(host, sourceId, "1001");

        await using (var db = await host.ContextAsync())
        {
            var row = await db.Invitations.AsNoTracking().SingleAsync(i => i.Id == invitation.Id, Ct);
            Assert.Equal(("Heim", (string?)null), (row.PresetName, row.PresetAvatarFile));
        }
        using var preview = await host.Client.PostAsJsonAsync("/api/v1/auth/invite/preview", new { code = invitation.Code }, Ct);
        Assert.False((bool)(await host.ReadAsync<JsonObject>(preview))["hasAvatar"]!);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Refused_previews_count_as_failed_attempts_and_then_a_valid_code_waits_too(DatabaseKind kind)
    {
        var (host, sourceId) = await StartAsync(kind, postgres, Scenario());
        await using var _ = host;
        var invitation = await InviteAsync(host, sourceId, "1001");

        var refused = new List<(HttpStatusCode, string?)>();
        foreach (var body in new object[] { new { code = "0000-0000-0000-0000-0000-0000-00" }, new { code = (string?)null }, new { }, new { code = "" } }
            .Take(FailedAttemptThrottle.FreeAttempts + 1))
        {
            using var response = await host.Client.PostAsJsonAsync("/api/v1/auth/invite/preview", body, Ct);
            refused.Add((response.StatusCode, await ItemHost.CodeAsync(response)));
        }
        using var throttled = await host.Client.PostAsJsonAsync("/api/v1/auth/invite/preview", new { code = invitation.Code }, Ct);

        Assert.All(refused, r => Assert.Equal((HttpStatusCode.BadRequest, "auth.code_invalid"), r));
        Assert.Equal(FailedAttemptThrottle.FreeAttempts + 1, refused.Count);
        Assert.Equal((HttpStatusCode.TooManyRequests, ProblemCodes.TooManyAttempts), (throttled.StatusCode, await ItemHost.CodeAsync(throttled)));
    }

    /// <summary>The fake answers with text; image bodies are stored base64 so the PNG bytes reach the client unchanged.</summary>
    private sealed class Base64Images(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            if (response.Content.Headers.ContentType?.MediaType == "image/png")
            {
                var bytes = Convert.FromBase64String(await response.Content.ReadAsStringAsync(cancellationToken));
                response.Content = new ByteArrayContent(bytes);
                response.Content.Headers.ContentType = new("image/png");
            }
            return response;
        }
    }
}
