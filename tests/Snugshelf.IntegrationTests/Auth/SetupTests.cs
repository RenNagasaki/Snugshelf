using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Api;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Users;

namespace Snugshelf.IntegrationTests.Auth;

/// <summary>Ersteinrichtung (D18, §11): Startschritt 13, <c>POST /setup</c> und der Admin aus den Einstellungen.</summary>
public sealed class SetupTests(PostgresFixture postgres)
{
    private const string Password = "correct horse";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string TokenFile(AuthHost host) => Path.Combine(host.Database.Root, "config", SetupTokenStore.FileName);

    private static Task<HttpResponseMessage> SetupAsync(AuthHost host, string? token, string name = "admin", string password = Password) =>
        host.Client.PostAsJsonAsync("/api/v1/setup", new { setupToken = token, username = name, password }, Ct);

    private static async Task<bool> SetupRequiredAsync(AuthHost host) =>
        (await host.Client.GetFromJsonAsync<SystemInfoResponse>("/api/v1/system/info", AuthHost.Json, Ct))!.SetupRequired;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Setup_needs_the_token_and_closes_for_good_after_the_first_admin(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        var path = TokenFile(host);
        Assert.True(File.Exists(path));
        var token = (await File.ReadAllTextAsync(path, Ct)).Trim();
        Assert.Contains(token, host.Host.Messages, StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));

        Assert.True(await SetupRequiredAsync(host));

        using (var without = await SetupAsync(host, null))
        {
            Assert.Equal(HttpStatusCode.Forbidden, without.StatusCode);
            Assert.Equal(ProblemCodes.SetupTokenInvalid, await AuthHost.CodeAsync(without, Ct));
        }
        using (var wrong = await SetupAsync(host, token + "x"))
            Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        using (var shortPassword = await SetupAsync(host, token, password: "short"))
            Assert.Equal(ProblemCodes.PasswordInvalid, await AuthHost.CodeAsync(shortPassword, Ct));
        // Ein gescheitertes Anlegen lässt das Token gültig.
        Assert.True(File.Exists(path));

        using (var ok = await SetupAsync(host, token))
            Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        Assert.False(File.Exists(path));
        Assert.False(await SetupRequiredAsync(host));
        using (var again = await SetupAsync(host, token, "second"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, again.StatusCode);
            Assert.Equal(ProblemCodes.SetupCompleted, await AuthHost.CodeAsync(again, Ct));
        }

        var tokens = await host.LoginAsync("admin", Password, Ct);
        Assert.Equal("admin", tokens.Role);
        using (var me = await host.SendAsync(HttpMethod.Get, "/api/v1/users/me", tokens.AccessToken, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
            var view = await me.Content.ReadFromJsonAsync<UserView>(AuthHost.Json, Ct);
            Assert.Equal("admin", view?.Name);
            Assert.Equal(tokens.UserId, view?.Id);
        }
        await using (var db = await host.DbAsync(Ct))
            Assert.Equal(1, await db.SecurityAudits.CountAsync(a => a.Kind == SecurityAuditKind.SetupCompleted, Ct));

        // Nach einem Neustart bleibt /setup zu, es entsteht kein neues Token.
        await host.RestartAsync(Ct);
        Assert.False(File.Exists(path));
        using var afterRestart = await SetupAsync(host, token, "third");
        Assert.Equal(HttpStatusCode.Forbidden, afterRestart.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Token_from_the_settings_wins_and_no_file_is_written(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct, null, ("Setup:Token", "operator-chosen-setup-token"));

        Assert.False(File.Exists(TokenFile(host)));
        Assert.DoesNotContain("operator-chosen-setup-token", host.Host.Messages, StringComparison.Ordinal);
        using var ok = await SetupAsync(host, "operator-chosen-setup-token");
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Token_survives_a_restart_without_setup(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        var token = (await File.ReadAllTextAsync(TokenFile(host), Ct)).Trim();

        await host.RestartAsync(Ct);

        Assert.Equal(token, (await File.ReadAllTextAsync(TokenFile(host), Ct)).Trim());
        using var ok = await SetupAsync(host, token);
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Admin_from_the_settings_is_created_once_and_never_overwritten(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await using (var first = await database.StartHostAsync(Ct, ("Setup:AdminUser", "root"), ("Setup:AdminPassword", Password)))
        {
            Assert.True(first.ExitCode == ExitCodes.Ok, first.Messages);
            Assert.False(File.Exists(Path.Combine(database.Root, "config", SetupTokenStore.FileName)));
            using var client = first.CreateClient();
            using var setup = await client.PostAsJsonAsync("/api/v1/setup", new { setupToken = "anything", username = "x", password = Password }, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, setup.StatusCode);
            Assert.Equal(ProblemCodes.SetupCompleted, await AuthHost.CodeAsync(setup, Ct));
            using var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { username = "root", password = Password }, Ct);
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        }

        // Neuer Start mit anderem Passwort in den Einstellungen: ignoriert, das alte gilt weiter.
        await using var second = await database.StartHostAsync(Ct, ("Setup:AdminUser", "root"), ("Setup:AdminPassword", "a different password"));
        Assert.True(second.ExitCode == ExitCodes.Ok, second.Messages);
        Assert.Contains("are ignored", second.Messages, StringComparison.Ordinal);
        await using var db = database.CreateContexts().CreateDbContext();
        var admin = await db.Users.SingleAsync(u => !u.IsSystem, Ct);
        Assert.Equal(UserRole.Admin, admin.Role);
        Assert.True(second.Services.GetRequiredService<IPasswordHasher>().Verify(Password, admin.PasswordHash));
        Assert.Equal(1, await db.SecurityAudits.CountAsync(a => a.Kind == SecurityAuditKind.SetupCompleted, Ct));
    }
}
