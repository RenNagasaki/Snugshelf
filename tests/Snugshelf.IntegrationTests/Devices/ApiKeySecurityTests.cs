using System.Data.Common;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Devices;
using Snugshelf.Server.Http;

namespace Snugshelf.IntegrationTests.Devices;

/// <summary>
/// Security tests of API keys (ARCHITECTURE section 10, D138 decision 3): every way a key becomes invalid answers 401
/// <c>auth.api_key_invalid</c> on the first request after the commit with a warm cache, also later and after a restart,
/// without counting as a failed attempt; a revocation racing the request is caught by <c>decide</c>; unknown and
/// malformed keys are throttled per client partition without touching valid keys. Both providers.
/// </summary>
public sealed class ApiKeySecurityTests(PostgresFixture postgres)
{
    private const string Password = PlaybackHarness.AdminPassword;

    private static readonly IPAddress Client = IPAddress.Parse("192.0.2.10");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string UnknownKey() => ApiKeyText.Generate();

    private static List<(HttpStatusCode, string?)> FourFailuresThenThrottled() =>
        [.. Enumerable.Repeat((HttpStatusCode.Unauthorized, (string?)ProblemCodes.Unauthorized), 4), (HttpStatusCode.TooManyRequests, ProblemCodes.TooManyAttempts)];

    private sealed record Holder(User User, AuthTokens Tokens, ApiKeyCreated Key);

    private static async Task<Holder> HolderAsync(AuthHost host, string name, UserRole role = UserRole.User)
    {
        var user = await host.CreateUserAsync(name, Password, role, Ct);
        var tokens = await host.LoginAsync(name, Password, Ct);
        var key = await ApiKeyApi.CreateAsync(host, tokens.AccessToken, name + " key");
        // Warm cache: key cache and user state hold the valid key before the change.
        Assert.Equal((HttpStatusCode.OK, (string?)null), await ApiKeyApi.MeAsync(host, key.Key));
        return new Holder(user, tokens, key);
    }

    private static async Task<HttpStatusCode> SendAsync(AuthHost host, HttpMethod method, string path, string accessToken, object? body = null)
    {
        using var response = body is null
            ? await host.SendAsync(method, path, accessToken, Ct)
            : await host.SendJsonAsync(method, path, accessToken, body, Ct);
        return response.StatusCode;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_invalidation_answers_api_key_invalid_on_the_first_request_with_a_warm_cache(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        await host.CreateUserAsync("root", Password, UserRole.Admin, Ct);
        var root = await host.LoginAsync("root", Password, Ct);
        var disabled = await HolderAsync(host, "disabled");
        var loggedOut = await HolderAsync(host, "loggedout");
        var demoted = await HolderAsync(host, "demoted", UserRole.Admin);
        var deleted = await HolderAsync(host, "deleted");
        var ownRevoke = await HolderAsync(host, "ownrevoke");
        var adminRevoke = await HolderAsync(host, "adminrevoke");
        var rotated = await HolderAsync(host, "rotated");
        host.Clock.Advance(TimeSpan.FromSeconds(1));
        var results = new List<(string Case, HttpStatusCode Status, string? Code)>();

        async Task CheckAsync(string name, Holder holder, HttpStatusCode changed)
        {
            Assert.True(changed is HttpStatusCode.NoContent or HttpStatusCode.OK, $"{name}: {changed}");
            var (status, code) = await ApiKeyApi.MeAsync(host, holder.Key.Key);
            results.Add((name, status, code));
        }

        await CheckAsync("disable", disabled, await SendAsync(host, HttpMethod.Post, $"/api/v1/users/{disabled.User.Id}/disable", root.AccessToken));
        await CheckAsync("logout-all", loggedOut, await SendAsync(host, HttpMethod.Post, "/api/v1/auth/logout-all", loggedOut.Tokens.AccessToken));
        await CheckAsync("demotion", demoted, await SendAsync(host, HttpMethod.Patch, $"/api/v1/users/{demoted.User.Id}", root.AccessToken, new { role = "user" }));
        await CheckAsync("delete", deleted, await SendAsync(host, HttpMethod.Delete, $"{ApiKeyApi.KeysPath}/{deleted.Key.Id}", deleted.Tokens.AccessToken));
        await CheckAsync("own revoke", ownRevoke,
            await SendAsync(host, HttpMethod.Delete, $"{ApiKeyApi.OwnDevicesPath}/{ownRevoke.Key.DeviceId}", ownRevoke.Tokens.AccessToken));
        await CheckAsync("admin revoke", adminRevoke, await SendAsync(host, HttpMethod.Delete, $"/api/v1/devices/{adminRevoke.Key.DeviceId}", root.AccessToken));
        await CheckAsync("rotate", rotated,
            await SendAsync(host, HttpMethod.Post, "/api/v1/admin/keys/rotate", root.AccessToken, new { password = Password, revokeLogins = true }));

        var expected = new[] { "disable", "logout-all", "demotion", "delete", "own revoke", "admin revoke", "rotate" }
            .Select(c => (Case: c, Status: HttpStatusCode.Unauthorized, Code: (string?)ProblemCodes.ApiKeyInvalid)).ToList();
        Assert.Equal(expected, results);
        Assert.Empty(await ApiKeyApi.AuditsAsync(host, SecurityAuditKind.LoginFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_deleted_key_stays_invalid_after_six_minutes_and_a_restart_and_never_counts_as_a_failure(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        var holder = await HolderAsync(host, "anna");
        host.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(host, HttpMethod.Delete, $"{ApiKeyApi.KeysPath}/{holder.Key.Id}", holder.Tokens.AccessToken));
        var answers = new List<(HttpStatusCode, string?)>();

        host.Clock.Advance(TimeSpan.FromMinutes(6));
        for (var n = 0; n < 6; n++)
            answers.Add(await ApiKeyApi.MeAsync(host, holder.Key.Key, Client));
        await host.RestartAsync(Ct);
        for (var n = 0; n < 6; n++)
            answers.Add(await ApiKeyApi.MeAsync(host, holder.Key.Key, Client));

        // More than the free attempts from one address: a counted failure would end in 429.
        Assert.All(answers, a => Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.ApiKeyInvalid), a));
        Assert.Null(host.Service<IFailedAttemptThrottle>().RetryAfter(FailedAttemptKeys.ApiKey(Client)));
        Assert.Empty(await ApiKeyApi.AuditsAsync(host, SecurityAuditKind.LoginFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_revocation_between_the_handler_and_decide_is_answered_401(DatabaseKind kind)
    {
        var hooks = new UserAuthStateCacheHooks();
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct, s => s.AddSingleton(hooks));
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var key = await ApiKeyApi.CreateAsync(host, admin.AccessToken);
        Assert.Equal((HttpStatusCode.OK, (string?)null), await ApiKeyApi.MeAsync(host, key.Key));
        host.Clock.Advance(TimeSpan.FromSeconds(1));
        var raced = 0;
        hooks.AfterLoad = async (id, ct) =>
        {
            // The handler has read the state; the device is revoked before decide reads it, the cache is not told.
            if (id == admin.UserId && Interlocked.Exchange(ref raced, 1) == 0)
            {
                await using var db = await host.DbAsync(ct);
                var now = host.Clock.GetUtcNow();
                await db.Devices.Where(d => d.Id == key.DeviceId).ExecuteUpdateAsync(d => d.SetProperty(x => x.AccessRevokedAt, now), ct);
            }
        };
        host.Service<IUserAuthStateCache>().Invalidate(admin.UserId);

        using var response = await PlaybackHarness.SendDecideAsync(host, ApiKeyApi.AsTokens(key, admin.UserId),
            new { itemId = media.ItemId, deviceProfile = Profiles.Mkv }, Ct);

        Assert.Equal(1, raced);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(ProblemCodes.TokenRevoked, await AuthHost.CodeAsync(response, Ct));
        await using var check = await host.DbAsync(Ct);
        Assert.False(await check.PlaybackSessions.AnyAsync(s => s.DeviceId == key.DeviceId, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unknown_keys_are_throttled_per_partition_while_a_valid_key_still_works(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        var holder = await HolderAsync(host, "anna");
        var answers = new List<(HttpStatusCode, string?)>();

        for (var n = 0; n < 5; n++)
            answers.Add(await ApiKeyApi.MeAsync(host, UnknownKey(), Client));
        var auditsBefore = await ApiKeyApi.AuditsAsync(host, SecurityAuditKind.LoginFailed);
        using var throttled = await host.SendAsync(HttpMethod.Get, "/api/v1/users/me", UnknownKey(), Ct, Client);
        var valid = await ApiKeyApi.MeAsync(host, holder.Key.Key, Client);
        var otherPartition = await ApiKeyApi.MeAsync(host, UnknownKey(), IPAddress.Parse("198.51.100.7"));

        Assert.Equal(FourFailuresThenThrottled(), answers);
        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.Equal(ProblemCodes.TooManyAttempts, await AuthHost.CodeAsync(throttled, Ct));
        Assert.True(throttled.Headers.RetryAfter?.Delta is { } wait && wait > TimeSpan.Zero, throttled.Headers.RetryAfter?.ToString());
        Assert.Equal((HttpStatusCode.OK, (string?)null), valid);
        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.Unauthorized), otherPartition);

        var audit = Assert.Single(auditsBefore);
        Assert.Equal(((Guid?)null, (Guid?)null, Client.ToString()), (audit.UserId, audit.ActorId, audit.Ip));
        Assert.Equal(new JsonObject { ["count"] = 4, ["reason"] = ApiKeyAuthenticator.FailureReason }.ToJsonString(), audit.Detail);
        // The throttled requests wrote nothing: still the one merged row with count 4, plus the row of the other partition.
        var after = await ApiKeyApi.AuditsAsync(host, SecurityAuditKind.LoginFailed);
        Assert.Equal(new[] { (Client.ToString(), 4), ("198.51.100.7", 1) }, after.Select(a => (a.Ip!, ApiKeyApi.Detail(a)["count"]!.GetValue<int>())));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_malformed_key_never_queries_the_keys_but_counts_as_a_failure(DatabaseKind kind)
    {
        var counter = new ApiKeyQueryCounter();
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct, s =>
            s.AddSingleton<IDbContextFactory<SnugshelfDbContext>>(sp => new SnugshelfDbContextFactory(
                sp.GetRequiredService<IDatabaseProvider>(), sp.GetRequiredService<ILoggerFactory>(), b => b.AddInterceptors(new ForbiddenSqlGuard(), counter))));
        var holder = await HolderAsync(host, "anna");
        var answers = new List<(HttpStatusCode, string?)>();

        var malformedQueries = await counter.CountAsync(async () =>
        {
            foreach (var malformed in new[] { "snk1_short", holder.Key.Key + "A", holder.Key.Key[..^1] + "!" })
                answers.Add(await ApiKeyApi.MeAsync(host, malformed, Client));
        });
        var unknownQueries = await counter.CountAsync(async () => answers.Add(await ApiKeyApi.MeAsync(host, UnknownKey(), Client)));
        var throttledQueries = await counter.CountAsync(async () => answers.Add(await ApiKeyApi.MeAsync(host, holder.Key.Key + "B", Client)));

        Assert.Equal(FourFailuresThenThrottled(), answers);
        Assert.Equal((0, 1, 0), (malformedQueries, unknownQueries, throttledQueries));
        var audit = Assert.Single(await ApiKeyApi.AuditsAsync(host, SecurityAuditKind.LoginFailed));
        Assert.Equal(4, ApiKeyApi.Detail(audit)["count"]!.GetValue<int>());
        Assert.Equal(ApiKeyAuthenticator.FailureReason, ApiKeyApi.Detail(audit)["reason"]!.GetValue<string>());
    }

    /// <summary>Counts commands that read the <c>ApiKey</c> table while <see cref="CountAsync"/> runs.</summary>
    private sealed class ApiKeyQueryCounter : DbCommandInterceptor
    {
        private int _count;
        private volatile bool _counting;

        public async Task<int> CountAsync(Func<Task> action)
        {
            Interlocked.Exchange(ref _count, 0);
            _counting = true;
            try
            {
                await action();
            }
            finally
            {
                _counting = false;
            }
            return Volatile.Read(ref _count);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Count(command);
            return result;
        }

        private void Count(DbCommand command)
        {
            if (_counting && command.CommandText.Contains("\"ApiKey\"", StringComparison.Ordinal))
                Interlocked.Increment(ref _count);
        }
    }
}
