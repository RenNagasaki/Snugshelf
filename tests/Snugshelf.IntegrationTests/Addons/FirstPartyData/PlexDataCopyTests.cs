using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Addons.FirstParty;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Import.Plex;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Tests.Shared.FirstParty;
using Snugshelf.Tests.Shared.Plex;

namespace Snugshelf.IntegrationTests.Addons.FirstPartyData;

/// <summary>
/// The copy of the Plex client identifier into the store of <c>snugshelf.plex</c> (work package m8-plex-addon scope 7), with
/// the First-party fixture under that id, and once with the real addon. Both providers.
/// </summary>
public sealed class PlexDataCopyTests(PostgresFixture postgres)
{
    private const string AddonId = "snugshelf.plex";
    private const string Identifier = "snugshelf-0123456789abcdef0123456789abcdef";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A database an image without the addon ran on, its column set to <paramref name="identifier"/>.</summary>
    private async Task<FirstPartyHost> CreateAsync(DatabaseKind kind, string? identifier)
    {
        var images = await FirstPartyHost.CreateAsync(kind, postgres);
        await images.StartOnceAsync(Path.Combine(images.Db.Root, "no-bundle"));
        await SetColumnAsync(images, identifier);
        return images;
    }

    private static async Task SetColumnAsync(FirstPartyHost images, string? identifier)
    {
        await using var db = images.Db.CreateContexts().CreateDbContext();
        Assert.Equal(1, await db.ServerSettings.ExecuteUpdateAsync(u => u.SetProperty(s => s.PlexClientIdentifier, identifier), Ct));
    }

    private static async Task<string?> ColumnAsync(FirstPartyHost images)
    {
        await using var db = images.Db.CreateContexts().CreateDbContext();
        return (await db.ServerSettings.AsNoTracking().SingleAsync(Ct)).PlexClientIdentifier;
    }

    private static async Task<List<string>> RowsAsync(FirstPartyHost images)
    {
        await using var db = images.Db.CreateContexts().CreateDbContext();
        return [.. (await db.AddonData.AsNoTracking().Where(d => d.AddonId == AddonId).ToListAsync(Ct)).Select(d => $"{d.Scope} {d.Key}={d.Value}")];
    }

    private static async Task<string?> ReadByAddonAsync(ItemHost host)
    {
        var store = host.Host.Services.GetRequiredService<AddonRegistry>().Find(AddonId)!.Services.GetRequiredService<IAddonStore>();
        return (await store.GetAsync(AddonStoreTarget.Global(), "client-identifier", Ct))?.Value.GetString();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_identifier_arrives_as_a_json_string_under_the_key_of_the_addon_and_the_column_stays(DatabaseKind kind)
    {
        var images = await CreateAsync(kind, Identifier);
        using var database = images.Db;

        await images.StartOnceAsync(images.Bundle(images.Package(id: AddonId)));

        var state = await images.StateAsync(AddonId);
        Assert.Equal((AddonStatus.Loaded, 1), (state.Status, state.StoreSchemaVersion));
        Assert.Equal([$"Global client-identifier=\"{Identifier}\""], await RowsAsync(images));
        Assert.Equal(Identifier, await ColumnAsync(images));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_addon_reads_the_stored_text_unchanged(DatabaseKind kind)
    {
        const string Quoted = "id \"7\" \\ <a>";
        var images = await CreateAsync(kind, Quoted);
        using var database = images.Db;

        var read = await images.StartOnceAsync(images.Bundle(images.Package(id: AddonId)), ReadByAddonAsync);

        Assert.Equal(Quoted, read);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_real_addon_signs_in_with_the_identifier_of_the_previous_image(DatabaseKind kind)
    {
        var images = await CreateAsync(kind, Identifier);
        using var database = images.Db;
        var scenario = new PlexScenario();
        PlexSelfImportTests.SignedInUser(scenario);

        var authUrl = await images.StartOnceAsync(Path.Combine(images.Db.Root, "no-bundle"), async host =>
        {
            var pin = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, "/self-import/plex/pins"));
            await PlexSelfImportTests.SignInAsync(host, host.AdminId);
            return (string)pin["authUrl"]!;
        }, s =>
        {
            s.UseFirstPartyBundle(TestFirstPartyBundle.Default);
            PlexSeams.Use(s, scenario.Server.CreateHandler);
        });

        Assert.Contains($"clientID={Identifier}&", authUrl, StringComparison.Ordinal);
        Assert.Equal([Identifier], scenario.Server.Requests.Select(r => r.ClientIdentifier).Distinct());
        Assert.Equal([$"Global client-identifier=\"{Identifier}\""], await RowsAsync(images));
        Assert.Equal(Identifier, await ColumnAsync(images));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_an_identifier_nothing_is_written_and_the_addon_loads(DatabaseKind kind)
    {
        foreach (var identifier in new[] { null, "" })
        {
            var images = await CreateAsync(kind, identifier);
            using var database = images.Db;

            await images.StartOnceAsync(images.Bundle(images.Package(id: AddonId)));

            var state = await images.StateAsync(AddonId);
            Assert.Equal((AddonStatus.Loaded, 1), (state.Status, state.StoreSchemaVersion));
            Assert.Empty(await RowsAsync(images));
            Assert.Equal(identifier, await ColumnAsync(images));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_later_start_keeps_the_identifier_in_the_store_also_when_the_column_changed(DatabaseKind kind)
    {
        var images = await CreateAsync(kind, Identifier);
        using var database = images.Db;
        var bundle = images.Bundle(images.Package(id: AddonId));
        await images.StartOnceAsync(bundle);
        await SetColumnAsync(images, "snugshelf-of-the-previous-image");

        await images.StartOnceAsync(bundle);

        Assert.Equal([$"Global client-identifier=\"{Identifier}\""], await RowsAsync(images));
    }
}
