using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;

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
}
