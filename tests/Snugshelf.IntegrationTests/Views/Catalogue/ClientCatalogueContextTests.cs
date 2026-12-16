using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Data;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Views.Catalogue;
using static Snugshelf.IntegrationTests.Backup.BackupTestSupport;
using static Snugshelf.IntegrationTests.Views.Catalogue.CatalogueSamples;

namespace Snugshelf.IntegrationTests.Views.Catalogue;

/// <summary>
/// The <c>Snugshelf-Catalogue</c> header context (VIEWS.md 3, 6.2): states, <c>LastUsedAt</c> at most once a UTC day,
/// unknown after a row disappeared and after a restore that lacks the registration. Both providers.
/// </summary>
public sealed class ClientCatalogueContextTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Start = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);

    private static ClientCatalogueContext Context(IServiceProvider services, string? header)
    {
        var http = new DefaultHttpContext();
        if (header is not null)
            http.Request.Headers[ClientCatalogueContext.HeaderName] = header;
        return new ClientCatalogueContext(new HttpContextAccessor { HttpContext = http }, services.GetRequiredService<ClientCatalogueStore>());
    }

    private static async Task<DateTimeOffset> LastUsedAtAsync(ItemHost host, string hash)
    {
        await using var db = await host.ContextAsync();
        return await db.ClientCatalogues.AsNoTracking().Where(c => c.Hash == hash).Select(c => c.LastUsedAt).SingleAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_header_resolves_to_none_unknown_or_the_parsed_catalogue_once_per_request(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var store = host.Host.Services.GetRequiredService<ClientCatalogueStore>();
        var registered = Accepted(Sample());
        Assert.True(await store.RegisterAsync(registered, Ct));
        var unregistered = new string('b', 64);

        var none = await Context(host.Host.Services, null).GetAsync(Ct);
        var malformed = await Context(host.Host.Services, "not-a-hash").GetAsync(Ct);
        var unknown = await Context(host.Host.Services, unregistered).GetAsync(Ct);
        var request = Context(host.Host.Services, registered.Hash);
        var known = await request.GetAsync(Ct);
        await using (var db = await host.ContextAsync())
            await db.ClientCatalogues.ExecuteDeleteAsync(Ct);
        var again = await request.GetAsync(Ct);

        Assert.Equal((ClientCatalogueStatus.None, (string?)null), (none.Status, none.Hash));
        Assert.Equal((ClientCatalogueStatus.Unknown, "not-a-hash"), (malformed.Status, malformed.Hash));
        Assert.Equal((ClientCatalogueStatus.Unknown, unregistered, (ClientCatalogueDocument?)null), (unknown.Status, unknown.Hash, unknown.Catalogue));
        Assert.Equal((ClientCatalogueStatus.Known, registered.Hash), (known.Status, known.Hash));
        Assert.Equal(registered.Json, ClientCatalogueNormalizer.ToJson(known.Catalogue!));
        Assert.Same(known, again);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Last_used_is_written_once_a_utc_day_also_across_a_restart(DatabaseKind kind)
    {
        var clock = new FakeTimeProvider(Start);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<TimeProvider>(clock));
        var user = await host.AddUserAsync();
        var hash = Accepted(Sample()).Hash;
        using (var response = await host.Client.SendAsync(Register(Bytes(Sample()), TestAuth.User(user)), Ct))
            Assert.Equal(System.Net.HttpStatusCode.Created, response.StatusCode);
        var store = host.Host.Services.GetRequiredService<ClientCatalogueStore>();
        var contexts = host.Host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();

        clock.Advance(TimeSpan.FromHours(1));
        Assert.NotNull(await store.FindAsync(hash, Ct));
        var sameDay = await LastUsedAtAsync(host, hash);
        clock.Advance(TimeSpan.FromHours(1));
        Assert.NotNull(await new ClientCatalogueStore(contexts, clock).FindAsync(hash, Ct));
        var sameDayFreshCache = await LastUsedAtAsync(host, hash);
        clock.SetUtcNow(new DateTimeOffset(2026, 12, 17, 0, 0, 1, TimeSpan.Zero));
        Assert.NotNull(await store.FindAsync(hash, Ct));
        var nextDay = await LastUsedAtAsync(host, hash);
        clock.Advance(TimeSpan.FromHours(3));
        Assert.NotNull(await store.FindAsync(hash, Ct));
        var nextDayLater = await LastUsedAtAsync(host, hash);

        Assert.Equal(Start, sameDay);
        Assert.Equal(Start, sameDayFreshCache);
        Assert.Equal(new DateTimeOffset(2026, 12, 17, 0, 0, 1, TimeSpan.Zero), nextDay);
        Assert.Equal(nextDay, nextDayLater);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_cached_hash_whose_row_is_gone_answers_unknown_at_the_next_lookup(DatabaseKind kind)
    {
        var clock = new FakeTimeProvider(Start);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<TimeProvider>(clock));
        var store = host.Host.Services.GetRequiredService<ClientCatalogueStore>();
        var registered = Accepted(Sample());
        await store.RegisterAsync(registered, Ct);
        await using (var db = await host.ContextAsync())
            await db.ClientCatalogues.ExecuteDeleteAsync(Ct);
        clock.Advance(TimeSpan.FromDays(1));

        var gone = await Context(host.Host.Services, registered.Hash).GetAsync(Ct);
        Assert.True(await store.RegisterAsync(registered, Ct));
        var back = await Context(host.Host.Services, registered.Hash).GetAsync(Ct);

        Assert.Equal(ClientCatalogueStatus.Unknown, gone.Status);
        Assert.Equal(ClientCatalogueStatus.Known, back.Status);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_restore_that_predates_a_registration_makes_it_unknown(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var a = Accepted(Sample());
        var b = Accepted(Sample(platform: "ios"));
        await using (var host = await StartOkAsync(db))
            Assert.True(await host.Services.GetRequiredService<ClientCatalogueStore>().RegisterAsync(a, Ct));
        var archive = await BackupAsync(db);
        await using (var host = await StartOkAsync(db))
            Assert.True(await host.Services.GetRequiredService<ClientCatalogueStore>().RegisterAsync(b, Ct));

        await RestoreOkAsync(db, archive);

        await using (var host = await StartOkAsync(db))
        {
            Assert.Equal(ClientCatalogueStatus.Known, (await Context(host.Services, a.Hash).GetAsync(Ct)).Status);
            Assert.Equal(ClientCatalogueStatus.Unknown, (await Context(host.Services, b.Hash).GetAsync(Ct)).Status);
        }
    }
}
