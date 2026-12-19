using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Import.Sources;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Import;

/// <summary>Prüfung des <c>SourceInstanceKey</c> (D46, Review Restplan H-6) auf beiden Providern.</summary>
public sealed class SourceInstanceGuardTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ImportSource Source(string key, DateTimeOffset? archivedAt = null) => new()
    {
        Type = "plex",
        Name = key,
        SourceInstanceKey = key,
        ArchivedAt = archivedAt,
        CreatedAt = DateTimeOffset.UnixEpoch,
    };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task New_and_existing_sources_are_checked_against_every_stored_key(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var guard = new SourceInstanceGuard();
        var active = Source("active");
        var archived = Source("archived", DateTimeOffset.UnixEpoch);
        await using (var db = await host.ContextAsync())
        {
            db.ImportSources.AddRange(active, archived);
            await db.SaveChangesAsync(Ct);
        }

        await using var check = await host.ContextAsync();
        Assert.Equal(SourceInstanceCheck.Ok, await guard.CheckNewAsync(check, "plex", "fresh", Ct));
        Assert.Equal(SourceInstanceCheck.Ok, await guard.CheckNewAsync(check, "jellyfin", "active", Ct));
        Assert.Equal(SourceInstanceCheck.Exists, await guard.CheckNewAsync(check, "plex", "active", Ct));
        Assert.Equal(SourceInstanceCheck.Archived, await guard.CheckNewAsync(check, "plex", "archived", Ct));

        Assert.Equal(SourceInstanceCheck.Ok, await guard.CheckExistingAsync(check, active, "active", false, Ct));
        Assert.Equal(SourceInstanceCheck.Mismatch, await guard.CheckExistingAsync(check, active, "moved", false, Ct));
        Assert.Equal(SourceInstanceCheck.Exists, await guard.CheckExistingAsync(check, active, "archived", true, Ct));
        Assert.Equal("active", active.SourceInstanceKey);
        Assert.Equal(SourceInstanceCheck.Replaced, await guard.CheckExistingAsync(check, active, "moved", true, Ct));
        Assert.Equal("moved", active.SourceInstanceKey);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Connections_round_trip_and_archived_sources_have_none(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var connections = host.Host.Services.GetRequiredService<ImportSourceConnections>();
        var source = Source("one");
        source.ConfigEncrypted = connections.Protect(new SourceConnection(new Uri("http://192.0.2.10:32400"), "secret"));
        Assert.DoesNotContain("secret", source.ConfigEncrypted, StringComparison.Ordinal);
        await using (var db = await host.ContextAsync())
        {
            db.ImportSources.Add(source);
            await db.SaveChangesAsync(Ct);
        }

        await using var check = await host.ContextAsync();
        var resolved = await connections.ResolveAsync(check, source, Ct);
        Assert.Equal(new SourceConnection(new Uri("http://192.0.2.10:32400"), "secret"), resolved);
        Assert.False(await connections.UsesTokenFileAsync(check, source, Ct));
        source.ArchivedAt = DateTimeOffset.UnixEpoch;
        Assert.Null(await connections.ResolveAsync(check, source, Ct));
        source.ArchivedAt = null;
        source.ConfigEncrypted = "garbage";
        Assert.Null(await connections.ResolveAsync(check, source, Ct));
    }
}
