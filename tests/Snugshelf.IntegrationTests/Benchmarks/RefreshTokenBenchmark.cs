using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.IntegrationTests.Benchmarks;

/// <summary>
/// Benchmark 5 (ROADMAP M1, D57): Refresh-Pfad mit 1 Mio. <c>RefreshToken</c>-Zeilen (Indexe <c>Hash</c> und <c>FamilyId</c>)
/// in zwei Verteilungen: 120 Familien à ~8.300 Zeilen (realistisch nach DATA_MODEL) und 10.000 à 100. Gemessen über die
/// echte Anmeldung (<see cref="AuthHost"/>): <c>POST /auth/refresh</c>, Widerruf einer Familie (Reuse), Abmelden eines
/// Devices, „Abmelden auf allen Geräten“ eines Users mit vielen Familien und der <c>housekeeping</c>-Schritt für
/// abgelaufene Tokens (10 % der Zeilen). Die Policy <c>api</c> steht im Benchmark-Host auf <see cref="ApiPermitLimit"/>.
/// </summary>
[Trait(Bench.Category, Bench.Name)]
public sealed class RefreshTokenBenchmark(PostgresFixture postgres)
{
    private const int Rows = 1_000_000;
    private const int Refreshes = 200;
    private const int ApiPermitLimit = 100_000;
    private const int BlockSize = 10_000;

    /// <summary>Familien des Benchmark-Users ohne Anmeldung im Test (nur Zeilen), damit er „viele Familien“ hat.</summary>
    private const int ExtraUserFamilies = 20;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public sealed class Cases : TheoryData<DatabaseKind, int>
    {
        public Cases()
        {
            foreach (var kind in new[] { DatabaseKind.Postgres, DatabaseKind.Sqlite })
            {
                Add(kind, 120);
                Add(kind, 10_000);
            }
        }
    }

    [Theory]
    [ClassData(typeof(Cases))]
    public async Task Refresh_path_with_one_million_refresh_tokens(DatabaseKind kind, int families)
    {
        Bench.SkipUnlessEnabled();
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct, s => s.Configure<RateLimitOptions>(o =>
        {
            o.Api.PermitLimit = ApiPermitLimit;
            o.Auth.PermitLimit = ApiPermitLimit;
        }));
        var user = await host.CreateUserAsync("bench", "bench-password-1", UserRole.User, Ct);
        // Drei echte Anmeldungen: Refresh-Kette und Reuse (A), Abmelden des Devices (B), „Abmelden auf allen Geräten“ (C).
        var a = await host.LoginAsync("bench", "bench-password-1", Ct);
        var b = await host.LoginAsync("bench", "bench-password-1", Ct);
        var c = await host.LoginAsync("bench", "bench-password-1", Ct);

        var setup = Stopwatch.StartNew();
        var perFamily = Rows / families;
        var expired = await SeedAsync(host, user, [a, b], families, perFamily);
        setup.Stop();

        var lines = new List<string>();
        // Refresh-Kette: je Aufruf Lesen über Hash, Nachfolger anlegen, Vorgänger ersetzen.
        var first = a.RefreshToken;
        var current = a.RefreshToken;
        var latencies = new List<double>();
        var throttled = 0;
        for (var n = 0; n < Refreshes; n++)
        {
            var started = Stopwatch.GetTimestamp();
            using var response = await host.RefreshResponseAsync(current, Ct);
            latencies.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throttled++;
                continue;
            }
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            current = (await response.Content.ReadFromJsonAsync<AuthTokens>(AuthHost.Json, Ct))!.RefreshToken;
        }
        lines.Add($"refresh p50 {Bench.Ms(Bench.Percentile(latencies, 50))} p95 {Bench.Ms(Bench.Percentile(latencies, 95))} "
            + $"max {Bench.Ms(latencies.Max())} over {Refreshes} calls, 429: {throttled}");

        // Reuse nach dem Intervall: widerruft die ganze Familie von A (~perFamily + 200 Zeilen).
        host.Clock.Advance(TimeSpan.FromMinutes(5));
        var reuse = Stopwatch.StartNew();
        using (var response = await host.RefreshResponseAsync(first, Ct))
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        reuse.Stop();
        lines.Add($"reuse revokes family of {perFamily + Refreshes} rows in {Bench.Ms(reuse.Elapsed.TotalMilliseconds)}");

        var logout = Stopwatch.StartNew();
        using (var response = await host.SendAsync(HttpMethod.Post, "/api/v1/auth/logout", b.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        logout.Stop();
        lines.Add($"logout of a device with {perFamily} rows {Bench.Ms(logout.Elapsed.TotalMilliseconds)}");

        var logoutAll = Stopwatch.StartNew();
        using (var response = await host.SendAsync(HttpMethod.Post, "/api/v1/auth/logout-all", c.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        logoutAll.Stop();
        lines.Add($"logout-all of a user with {ExtraUserFamilies + 3} families {Bench.Ms(logoutAll.Elapsed.TotalMilliseconds)}");

        var scheduler = host.Service<IJobScheduler>();
        var housekeeping = Stopwatch.StartNew();
        var job = await WaitAsync(host, (await scheduler.EnqueueAsync(new JobRequest(JobKinds.Housekeeping), Ct)).JobId);
        housekeeping.Stop();
        lines.Add($"housekeeping {job.State} in {Bench.S(housekeeping.Elapsed)} (all steps), result {job.Result}, {expired} expired rows seeded");
        await using (var db = await host.DbAsync(Ct))
            lines.Add($"rows after housekeeping {await db.RefreshTokens.CountAsync(Ct)}");

        await Bench.ReportAsync($"B5 {kind} {families} families × {perFamily}: {Rows} rows seeded in {Bench.S(setup.Elapsed)}, api PermitLimit {ApiPermitLimit}");
        foreach (var line in lines)
            await Bench.ReportAsync($"B5 {kind} {families} families: {line}");
        Assert.Equal(0, throttled);
        Assert.Equal(JobState.Succeeded, job.State);
    }

    /// <summary>
    /// <see cref="Rows"/> Zeilen in Blöcken über EF (ohne Raw SQL). Die ersten Familien gehören den echten Anmeldungen, danach
    /// <see cref="ExtraUserFamilies"/> weitere des Benchmark-Users, der Rest anderen Usern (je 100 Devices). Alle Zeilen außer
    /// der letzten je Familie sind ersetzt, jede zehnte ist abgelaufen. Gibt die Zahl der abgelaufenen zurück.
    /// </summary>
    private static async Task<int> SeedAsync(AuthHost host, User user, AuthTokens[] logins, int families, int perFamily)
    {
        var now = host.Clock.GetUtcNow();
        var owners = new List<(Guid Device, Guid Family)>();
        await using (var db = await host.DbAsync(Ct))
        {
            foreach (var login in logins)
                owners.Add((login.DeviceId, await db.RefreshTokens.Where(t => t.DeviceId == login.DeviceId).Select(t => t.FamilyId).SingleAsync(Ct)));
        }
        await using (var db = await host.DbAsync(Ct))
        {
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            User? owner = user;
            for (var f = owners.Count; f < families; f++)
            {
                if (f >= logins.Length + ExtraUserFamilies && (f - logins.Length - ExtraUserFamilies) % 100 == 0)
                {
                    owner = new User { Name = $"filler{f}", NameKey = $"filler{f}", Role = UserRole.User, CreatedAt = now };
                    db.Users.Add(owner);
                }
                var device = new Device { UserId = owner!.Id, Name = $"device{f}", Platform = "test", CreatedAt = now, LastSeenAt = now };
                db.Devices.Add(device);
                owners.Add((device.Id, Guid.CreateVersion7()));
            }
            await db.SaveChangesAsync(Ct);
        }

        var expired = 0;
        var pending = 0;
        var context = await host.DbAsync(Ct);
        try
        {
            context.ChangeTracker.AutoDetectChangesEnabled = false;
            for (var f = 0; f < families; f++)
            {
                var (device, family) = owners[f];
                for (var n = 0; n < perFamily; n++)
                {
                    var created = now - TimeSpan.FromHours(perFamily - n);
                    var isExpired = (f * perFamily + n) % 10 == 0;
                    expired += isExpired ? 1 : 0;
                    context.RefreshTokens.Add(new RefreshToken
                    {
                        DeviceId = device,
                        FamilyId = family,
                        Hash = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)),
                        UserTokenGeneration = 0,
                        CreatedAt = created,
                        // Gefüllte Familien bestehen aus ersetzten Vorgängern, der gültige Nachfolger ist die echte Anmeldung.
                        ReplacedAt = created + TimeSpan.FromMinutes(5),
                        ExpiresAt = isExpired ? now - TimeSpan.FromDays(1) : now + TimeSpan.FromDays(30),
                    });
                    if (++pending == BlockSize)
                    {
                        await context.SaveChangesAsync(Ct);
                        await context.DisposeAsync();
                        context = await host.DbAsync(Ct);
                        context.ChangeTracker.AutoDetectChangesEnabled = false;
                        pending = 0;
                    }
                }
            }
            await context.SaveChangesAsync(Ct);
        }
        finally
        {
            await context.DisposeAsync();
        }
        return expired;
    }

    private static async Task<Job> WaitAsync(AuthHost host, Guid id)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(30);
        while (true)
        {
            await using (var db = await host.DbAsync(Ct))
            {
                var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == id, Ct);
                if (job.State is JobState.Succeeded or JobState.Failed or JobState.Interrupted)
                    return job;
            }
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"Job {id} did not finish.");
            await Task.Delay(100, Ct);
        }
    }
}
