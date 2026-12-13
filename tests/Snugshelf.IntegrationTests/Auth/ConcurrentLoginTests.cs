using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.DeviceCodes;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.IntegrationTests.Auth;

/// <summary>
/// Zwei Anmeldungen desselben Users zur gleichen Zeit (CI-Befund 2026-11-29: zweiter Login 500 mit
/// <c>DbUpdateConcurrencyException</c>, weil beide dieselbe <c>Version</c> von User und Device gelesen hatten).
/// </summary>
public sealed class ConcurrentLoginTests(PostgresFixture postgres)
{
    private const string Password = "correct horse";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Nach <see cref="Arm"/> warten die nächsten beiden Passwortprüfungen aufeinander: Beide Logins haben den User
    /// dann gelesen, bevor einer speichert. Alle übrigen Prüfungen laufen durch.
    /// </summary>
    private sealed class RendezvousHasher(IPasswordHasher inner) : IPasswordHasher
    {
        private readonly CountdownEvent _arrived = new(2);
        private int _gated = int.MaxValue;

        public bool Met { get; private set; }

        public void Arm() => Interlocked.Exchange(ref _gated, 0);

        public string Hash(string password) => inner.Hash(password);

        public bool NeedsRehash(string hash) => inner.NeedsRehash(hash);

        public bool Verify(string password, string? hash)
        {
            if (Interlocked.Increment(ref _gated) is > 0 and <= 2)
            {
                _arrived.Signal();
                if (_arrived.Wait(TimeSpan.FromSeconds(30)))
                    Met = true;
            }
            return inner.Verify(password, hash);
        }
    }

    private static async Task<(AuthHost Host, User User, RendezvousHasher Hasher)> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        RendezvousHasher? hasher = null;
        var host = await AuthHost.StartAsync(kind, postgres, Ct, s => s.AddSingleton<IPasswordHasher>(sp =>
            hasher = new RendezvousHasher(ActivatorUtilities.CreateInstance<Argon2idPasswordHasher>(sp))));
        var user = await host.CreateUserAsync("alice", Password, UserRole.User, Ct);
        return (host, user, hasher!);
    }

    private static async Task<(HttpStatusCode Status, AuthTokens? Tokens)[]> LoginTwiceAsync(AuthHost host, Guid? deviceId)
    {
        async Task<(HttpStatusCode, AuthTokens?)> One()
        {
            using var response = await host.LoginResponseAsync("alice", Password, deviceId, Ct);
            return (response.StatusCode, response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<AuthTokens>(AuthHost.Json, Ct)
                : null);
        }
        return await Task.WhenAll(Task.Run(One, Ct), Task.Run(One, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_simultaneous_logins_of_one_user_both_succeed_with_their_own_device(DatabaseKind kind)
    {
        var (host, user, hasher) = await StartAsync(kind, postgres);
        await using var _ = host;
        hasher.Arm();

        var results = await LoginTwiceAsync(host, deviceId: null);

        Assert.True(hasher.Met, "Beide Logins müssen gleichzeitig in der Passwortprüfung gewesen sein.");
        Assert.All(results, r => Assert.Equal(HttpStatusCode.OK, r.Status));
        Assert.NotEqual(results[0].Tokens!.DeviceId, results[1].Tokens!.DeviceId);
        await using var db = await host.DbAsync(Ct);
        Assert.Equal(2, await db.Devices.CountAsync(d => d.UserId == user.Id, Ct));
        Assert.Equal(2, await db.RefreshTokens.Select(t => t.FamilyId).Distinct().CountAsync(Ct));
        Assert.Equal(2, await db.SecurityAudits.CountAsync(a => a.Kind == SecurityAuditKind.Login && a.UserId == user.Id, Ct));
        Assert.Equal(host.Clock.GetUtcNow(), (await db.Users.SingleAsync(u => u.Id == user.Id, Ct)).LastLoginAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_simultaneous_logins_on_the_same_device_both_succeed_and_keep_that_device(DatabaseKind kind)
    {
        var (host, user, hasher) = await StartAsync(kind, postgres);
        await using var _ = host;
        var first = await host.LoginAsync("alice", Password, Ct);
        // Ohne neue Zeit schriebe der zweite Login dieselben Werte, EF sähe keine Änderung und nichts kollidierte.
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        hasher.Arm();

        var results = await LoginTwiceAsync(host, first.DeviceId);

        Assert.True(hasher.Met, "Beide Logins müssen gleichzeitig in der Passwortprüfung gewesen sein.");
        Assert.All(results, r => Assert.Equal(HttpStatusCode.OK, r.Status));
        Assert.All(results, r => Assert.Equal(first.DeviceId, r.Tokens!.DeviceId));
        await using var db = await host.DbAsync(Ct);
        Assert.Equal(1, await db.Devices.CountAsync(d => d.UserId == user.Id, Ct));
        Assert.Equal(3, await db.RefreshTokens.Select(t => t.FamilyId).Distinct().CountAsync(Ct));
    }
    /// <summary>
    /// Rounds of sign-ins: after <see cref="Arm"/> every sign-in waits at the start of its write transaction until all
    /// sign-ins still running have arrived, so they all read before any of them writes, on every attempt. A sign-in
    /// leaves when its transaction commits. Each round advances the clock by a second, as a real clock would between
    /// attempts (with the same time a retry would write unchanged values and EF would see no change).
    /// </summary>
    private sealed class SignInRounds : DbTransactionInterceptor
    {
        private readonly ConditionalWeakTable<DbContext, Barrier> _members = [];
        private Barrier? _barrier;

        public int Rounds { get; private set; }

        public void Arm(int signIns, FakeTimeProvider clock) =>
            Volatile.Write(ref _barrier, new Barrier(signIns, _ =>
            {
                Rounds++;
                clock.Advance(TimeSpan.FromSeconds(1));
            }));

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(eventData);
            if (Volatile.Read(ref _barrier) is { } barrier && eventData.Context is { } db && IsSignIn(db))
            {
                _members.AddOrUpdate(db, barrier);
                if (!barrier.SignalAndWait(TimeSpan.FromSeconds(30), cancellationToken))
                    throw new TimeoutException("Not every sign-in reached the round.");
            }
            return ValueTask.FromResult(result);
        }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(eventData);
            if (eventData.Context is { } db && _members.TryGetValue(db, out var barrier))
            {
                _members.Remove(db);
                barrier.RemoveParticipant();
            }
            return Task.CompletedTask;
        }
    }

    /// <summary>After <see cref="Arm"/> every save of a sign-in fails with a concurrency conflict, as if each lost a race.</summary>
    private sealed class PersistentConflict : SaveChangesInterceptor
    {
        private volatile bool _armed;
        private int _conflicts;

        public int Conflicts => Volatile.Read(ref _conflicts);

        public void Arm() => _armed = true;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(eventData);
            if (_armed && eventData.Context is { } db && IsSignIn(db))
            {
                Interlocked.Increment(ref _conflicts);
                throw new DbUpdateConcurrencyException("Simulated concurrent change of the user.");
            }
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Runs <see cref="Arm"/>'s action once, after the next sign-in has read and before its write transaction starts.</summary>
    private sealed class BeforeSignInWrite : DbTransactionInterceptor
    {
        private Func<Task>? _action;

        public void Arm(Func<Task> action) => Volatile.Write(ref _action, action);

        public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(eventData);
            if (eventData.Context is { } db && IsSignIn(db) && Interlocked.Exchange(ref _action, null) is { } action)
                await action();
            return result;
        }
    }

    /// <summary>A sign-in (login or device code redemption): it adds a refresh token.</summary>
    private static bool IsSignIn(DbContext db) =>
        db.ChangeTracker.Entries<RefreshToken>().Any(e => e.State == EntityState.Added);

    private static Action<IServiceCollection> Interceptors(params IInterceptor[] interceptors) => s =>
        s.AddSingleton<IDbContextFactory<SnugshelfDbContext>>(sp => new SnugshelfDbContextFactory(
            sp.GetRequiredService<IDatabaseProvider>(), sp.GetRequiredService<ILoggerFactory>(),
            b => b.AddInterceptors([new ForbiddenSqlGuard(), .. interceptors]), sp.GetRequiredService<TimeProvider>()));

    private static async Task<(HttpStatusCode Status, AuthTokens? Tokens)> OutcomeAsync(Task<HttpResponseMessage> call)
    {
        using var response = await call;
        return (response.StatusCode, response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<AuthTokens>(AuthHost.Json, Ct)
            : null);
    }

    private static Task<(HttpStatusCode Status, AuthTokens? Tokens)> LoginInBackground(AuthHost host, Guid? deviceId, string password = Password) =>
        Task.Run(() => OutcomeAsync(host.LoginResponseAsync("alice", password, deviceId, Ct)), Ct);

    private static async Task<(AuthHost Host, User User, SignInRounds Rounds)> StartWithRoundsAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var rounds = new SignInRounds();
        var host = await AuthHost.StartAsync(kind, postgres, Ct, Interceptors(rounds));
        var user = await host.CreateUserAsync("alice", Password, UserRole.User, Ct);
        return (host, user, rounds);
    }

    /// <summary>Time of the latest login of the user: <c>LastLoginAt</c> only moves forward to it.</summary>
    private static async Task<DateTimeOffset> LastLoginAuditAtAsync(SnugshelfDbContext db, Guid userId) =>
        (await db.SecurityAudits.AsNoTracking().Where(a => a.Kind == SecurityAuditKind.Login && a.UserId == userId)
            .Select(a => a.At).ToListAsync(Ct)).Max();

    private static async Task<User> UserRowAsync(AuthHost host, Guid id)
    {
        await using var db = await host.DbAsync(Ct);
        return await db.Users.AsNoTracking().SingleAsync(u => u.Id == id, Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Six_simultaneous_logins_of_one_user_with_their_own_devices_all_succeed(DatabaseKind kind)
    {
        var (host, user, rounds) = await StartWithRoundsAsync(kind, postgres);
        await using var _ = host;
        var before = await UserRowAsync(host, user.Id);
        var signInTime = host.Clock.GetUtcNow();
        rounds.Arm(6, host.Clock);

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => LoginInBackground(host, deviceId: null)));

        Assert.True(rounds.Rounds >= 1, "All logins must have read before any of them wrote.");
        Assert.Equal(Enumerable.Repeat(HttpStatusCode.OK, 6), results.Select(r => r.Status));
        Assert.Equal(6, results.Select(r => r.Tokens!.DeviceId).Distinct().Count());
        await using var db = await host.DbAsync(Ct);
        Assert.Equal(6, await db.Devices.CountAsync(d => d.UserId == user.Id, Ct));
        Assert.Equal(6, await db.SecurityAudits.CountAsync(a => a.Kind == SecurityAuditKind.Login && a.UserId == user.Id, Ct));
        var after = await UserRowAsync(host, user.Id);
        Assert.Equal((signInTime, signInTime, before.Version), (after.LastLoginAt, after.LastActivityAt, after.Version));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_device_code_redemption_among_four_simultaneous_logins_of_the_approver_all_succeed(DatabaseKind kind)
    {
        var rounds = new SignInRounds();
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres, Interceptors(rounds));
        var host = rig.Host;
        var started = await rig.StartCodeAsync();
        await rig.ApproveAsync(rig.AliceTokens.AccessToken, started.UserCode);
        // The setup login wrote the current time; without a new time the sign-ins would leave the user unchanged.
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        rounds.Arm(5, host.Clock);

        var logins = Enumerable.Range(0, 4).Select(_ => LoginInBackground(host, deviceId: null, DeviceCodeRig.Password)).ToList();
        var redemption = Task.Run(() => OutcomeAsync(rig.PollAsync(started.DeviceCode)), Ct);
        var results = await Task.WhenAll([.. logins, redemption]);

        Assert.True(rounds.Rounds >= 1, "All sign-ins must have read before any of them wrote: " + string.Join(", ", results.Select(r => r.Status)));
        Assert.Equal(Enumerable.Repeat(HttpStatusCode.OK, 5), results.Select(r => r.Status));
        Assert.Equal(5, results.Select(r => r.Tokens!.DeviceId).Distinct().Count());
        Assert.Equal(rig.Alice.Id, (await redemption).Tokens!.UserId);
        var code = await rig.CodeRowAsync(started.DeviceCode);
        Assert.Equal((await redemption).Tokens!.DeviceId, code.DeviceId);
        await using var db = await host.DbAsync(Ct);
        Assert.Equal(6, await db.Devices.CountAsync(d => d.UserId == rig.Alice.Id, Ct));
        Assert.Equal(await LastLoginAuditAtAsync(db, rig.Alice.Id), (await UserRowAsync(host, rig.Alice.Id)).LastLoginAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_simultaneous_logins_re_adopting_the_same_device_both_keep_it(DatabaseKind kind)
    {
        var (host, user, rounds) = await StartWithRoundsAsync(kind, postgres);
        await using var _ = host;
        var first = await host.LoginAsync("alice", Password, Ct);
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        var signInTime = host.Clock.GetUtcNow();
        rounds.Arm(2, host.Clock);

        var results = await Task.WhenAll(LoginInBackground(host, first.DeviceId), LoginInBackground(host, first.DeviceId));

        Assert.True(rounds.Rounds >= 1, "Both logins must have read before either wrote.");
        Assert.Equal(Enumerable.Repeat(HttpStatusCode.OK, 2), results.Select(r => r.Status));
        Assert.All(results, r => Assert.Equal(first.DeviceId, r.Tokens!.DeviceId));
        await using var db = await host.DbAsync(Ct);
        var device = await db.Devices.AsNoTracking().SingleAsync(d => d.UserId == user.Id, Ct);
        Assert.Equal((first.DeviceId, (DateTimeOffset?)null), (device.Id, device.AccessRevokedAt));
        Assert.Equal(3, await db.RefreshTokens.Select(t => t.FamilyId).Distinct().CountAsync(Ct));
        var lastSignIn = await LastLoginAuditAtAsync(db, user.Id);
        Assert.True(lastSignIn >= signInTime, $"The last sign-in at {lastSignIn:O} is before the round at {signInTime:O}.");
        Assert.Equal((lastSignIn, lastSignIn), (device.LastSeenAt, (await UserRowAsync(host, user.Id)).LastLoginAt));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_login_that_keeps_conflicting_answers_503_with_retry_after_and_writes_nothing(DatabaseKind kind)
    {
        var conflict = new PersistentConflict();
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct, Interceptors(conflict));
        var user = await host.CreateUserAsync("alice", Password, UserRole.User, Ct);
        conflict.Arm();

        using var response = await host.LoginResponseAsync("alice", Password, null, Ct);

        Assert.Equal((HttpStatusCode.ServiceUnavailable, "1", ProblemCodes.Unavailable),
            (response.StatusCode, response.Headers.RetryAfter?.ToString(), await AuthHost.CodeAsync(response, Ct)));
        Assert.Equal(3, conflict.Conflicts);
        await using var db = await host.DbAsync(Ct);
        Assert.Equal(0, await db.Devices.CountAsync(d => d.UserId == user.Id, Ct));
        Assert.Equal(0, await db.SecurityAudits.CountAsync(a => a.Kind == SecurityAuditKind.Login, Ct));
        var after = await UserRowAsync(host, user.Id);
        Assert.Equal(((DateTimeOffset?)null, (DateTimeOffset?)null), (after.LastLoginAt, after.LastActivityAt));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_redemption_that_keeps_conflicting_answers_503_with_retry_after_and_leaves_the_code_open(DatabaseKind kind)
    {
        var conflict = new PersistentConflict();
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres, Interceptors(conflict));
        var started = await rig.StartCodeAsync();
        await rig.ApproveAsync(rig.AliceTokens.AccessToken, started.UserCode);
        await using (var db = await rig.Host.DbAsync(Ct))
            Assert.Equal(1, await db.Devices.CountAsync(d => d.UserId == rig.Alice.Id, Ct));
        conflict.Arm();

        using var response = await rig.PollAsync(started.DeviceCode);

        Assert.Equal((HttpStatusCode.ServiceUnavailable, "1", ProblemCodes.Unavailable),
            (response.StatusCode, response.Headers.RetryAfter?.ToString(), await AuthHost.CodeAsync(response, Ct)));
        Assert.Equal(3, conflict.Conflicts);
        var code = await rig.CodeRowAsync(started.DeviceCode);
        Assert.Equal(((DateTimeOffset?)null, (Guid?)null), (code.RedeemedAt, code.DeviceId));
        await using var check = await rig.Host.DbAsync(Ct);
        Assert.Equal(1, await check.Devices.CountAsync(d => d.UserId == rig.Alice.Id, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_login_racing_a_logout_all_of_the_user_returns_tokens_of_the_new_generation(DatabaseKind kind)
    {
        var hook = new BeforeSignInWrite();
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct, Interceptors(hook));
        var user = await host.CreateUserAsync("alice", Password, UserRole.User, Ct);
        var other = await host.LoginAsync("alice", Password, Ct);
        HttpStatusCode logoutAll = default;
        hook.Arm(async () =>
        {
            using var response = await host.SendAsync(HttpMethod.Post, "/api/v1/auth/logout-all", other.AccessToken, Ct);
            logoutAll = response.StatusCode;
        });

        var tokens = await host.LoginAsync("alice", Password, Ct);

        Assert.Equal(HttpStatusCode.NoContent, logoutAll);
        await using var db = await host.DbAsync(Ct);
        var generation = (await UserRowAsync(host, user.Id)).TokenGeneration;
        var family = await db.RefreshTokens.AsNoTracking().Where(t => t.DeviceId == tokens.DeviceId).Select(t => t.UserTokenGeneration).SingleAsync(Ct);
        Assert.Equal(generation, family);
        using var refreshed = await host.RefreshResponseAsync(tokens.RefreshToken, Ct);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
    }
}
