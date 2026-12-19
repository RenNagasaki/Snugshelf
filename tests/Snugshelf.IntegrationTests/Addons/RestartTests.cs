using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Http;
using Snugshelf.Server.Startup;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// <c>POST /admin/restart</c> (plan <c>m8-addon-loader</c> T6, criterion "Restart"): password, <c>Server:AllowRestart</c>
/// and a running backup refuse it; otherwise 202, audit <c>ServerRestarted</c>, then the host's lifetime stops with
/// exit code 0. Both providers.
/// </summary>
public sealed class RestartTests(PostgresFixture postgres)
{
    private const string Password = "correct horse";
    private const string RestartPath = "/api/v1/admin/restart";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Admin(AuthHost Host, User Root, string AccessToken);

    private async Task<Admin> AdminAsync(DatabaseKind kind, params (string Key, string? Value)[] settings)
    {
        var host = await AuthHost.StartAsync(kind, postgres, Ct, settings: settings);
        var root = await host.CreateUserAsync("root", Password, UserRole.Admin, Ct);
        return new Admin(host, root, (await host.LoginAsync("root", Password, Ct)).AccessToken);
    }

    private static Task<HttpResponseMessage> RestartAsync(Admin admin, string password, string? accessToken = null) =>
        admin.Host.SendJsonAsync(HttpMethod.Post, RestartPath, accessToken ?? admin.AccessToken, new { password }, Ct);

    private static async Task<int> RestartAuditsAsync(AuthHost host)
    {
        await using var db = await host.DbAsync(Ct);
        return (await db.SecurityAudits.AsNoTracking().ToListAsync(Ct)).Count(a => a.Kind == SecurityAuditKind.ServerRestarted);
    }

    private static bool Stopping(AuthHost host) => host.Service<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_confirmed_restart_answers_202_audits_and_stops_with_exit_code_0(DatabaseKind kind)
    {
        var admin = await AdminAsync(kind);
        await using var _ = admin.Host;
        var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = admin.Host.Service<IHostApplicationLifetime>().ApplicationStopping.Register(() => stopping.TrySetResult());

        var exitCode = admin.Host.Service<ProcessExitCode>();
        exitCode.Set(ExitCodes.Ok + 1);

        var response = await RestartAsync(admin, Password);
        await stopping.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(ExitCodes.Ok, exitCode.Code);
        await using var db = await admin.Host.DbAsync(Ct);
        var audit = (await db.SecurityAudits.AsNoTracking().ToListAsync(Ct)).Single(a => a.Kind == SecurityAuditKind.ServerRestarted);
        Assert.Equal(admin.Root.Id, audit.ActorId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_wrong_password_answers_403_and_keeps_the_server_running(DatabaseKind kind)
    {
        var admin = await AdminAsync(kind);
        await using var _ = admin.Host;

        var response = await RestartAsync(admin, "wrong horse");

        Assert.Equal((HttpStatusCode.Forbidden, ProblemCodes.InvalidCredentials), (response.StatusCode, await AuthHost.CodeAsync(response, Ct)));
        Assert.Equal((0, false), (await RestartAuditsAsync(admin.Host), Stopping(admin.Host)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task With_AllowRestart_false_it_answers_409_feature_unavailable(DatabaseKind kind)
    {
        var admin = await AdminAsync(kind, ("Server:AllowRestart", "false"));
        await using var _ = admin.Host;

        var response = await RestartAsync(admin, Password);

        Assert.Equal((HttpStatusCode.Conflict, AddonErrors.FeatureUnavailable), (response.StatusCode, await AuthHost.CodeAsync(response, Ct)));
        Assert.Equal((0, false), (await RestartAuditsAsync(admin.Host), Stopping(admin.Host)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_running_backup_answers_409_server_busy(DatabaseKind kind)
    {
        var admin = await AdminAsync(kind);
        await using var _ = admin.Host;
        await using (var db = await admin.Host.DbAsync(Ct))
        {
            var now = admin.Host.Clock.GetUtcNow();
            db.Jobs.Add(new Job { Kind = JobKinds.Backup, State = JobState.Running, CreatedAt = now, StartedAt = now });
            await db.SaveChangesAsync(Ct);
        }

        var response = await RestartAsync(admin, Password);

        Assert.Equal((HttpStatusCode.Conflict, AddonErrors.ServerBusy), (response.StatusCode, await AuthHost.CodeAsync(response, Ct)));
        Assert.Equal((0, false), (await RestartAuditsAsync(admin.Host), Stopping(admin.Host)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_user_is_refused_by_the_admin_policy(DatabaseKind kind)
    {
        var admin = await AdminAsync(kind);
        await using var _ = admin.Host;
        await admin.Host.CreateUserAsync("bob", Password, UserRole.User, Ct);
        var bob = await admin.Host.LoginAsync("bob", Password, Ct);

        var response = await RestartAsync(admin, Password, bob.AccessToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal((0, false), (await RestartAuditsAsync(admin.Host), Stopping(admin.Host)));
    }
}
