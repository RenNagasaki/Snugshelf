using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.DataDeletion;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Tests.Shared.FirstParty;
using static Snugshelf.IntegrationTests.Addons.DataDeletion.DataDeletionHost;

namespace Snugshelf.IntegrationTests.Addons.DataDeletion;

/// <summary><c>IAddonDataDeletion.CheckAsync</c> (work package scope item 13): row, status, folder, libraries and import sources (both providers).</summary>
public sealed class AddonDataDeletionCheckTests(PostgresFixture postgres)
{
    private static readonly TestFirstPartyBundle WithoutPlex = new(TestFirstPartyBundle.FoldersWithout(AddonFixtures.PlexId));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_removed_addon_without_libraries_or_open_sources_answers_its_row(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var row = await host.AddStateAsync(Gone);
        await host.AddAsync(Library(VideoTypeNames.Movies, "Movies"));
        await host.AddAsync(new ImportSource { Type = Gone + ":shop", Name = "Archived", SourceInstanceKey = "a", ArchivedAt = T0, CreatedAt = T0 });
        await host.AddAsync(new ImportSource { Type = Other + ":shop", Name = "Other", SourceInstanceKey = "b", CreatedAt = T0 });
        Directory.CreateDirectory(Path.Combine(host.AddonsRoot, Other));

        var outcome = await host.Deletion.CheckAsync(Gone, Ct);

        Assert.Equal(new AddonDataDeletionTarget(row.Id, Gone), outcome.Value);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unknown_addon_is_not_found(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        await host.AddStateAsync(Other);

        var outcome = await host.Deletion.CheckAsync(Gone, Ct);

        Assert.Equal((404, AddonErrors.NotFound), (outcome.Problem!.Status, outcome.Problem.Code));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_addon_that_is_not_missing_or_still_has_its_folder_is_not_removed(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        await host.AddStateAsync(Gone, AddonStatus.Disabled);
        await host.AddStateAsync(Other);
        Directory.CreateDirectory(Path.Combine(host.AddonsRoot, Other));

        var notMissing = await host.Deletion.CheckAsync(Gone, Ct);
        var withFolder = await host.Deletion.CheckAsync(Other, Ct);

        Assert.Equal((409, AddonInstallErrors.NotRemoved), (notMissing.Problem!.Status, notMissing.Problem.Code));
        Assert.Equal((409, AddonInstallErrors.NotRemoved), (withFolder.Problem!.Status, withFolder.Problem.Code));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Libraries_of_the_addons_unregistered_types_and_open_import_sources_keep_the_data_in_use(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        await host.AddStateAsync(Gone, contributes: $$"""{"libraryTypes":["{{GoneType}}","{{VideoTypeNames.Movies}}"],"jobs":["sync"]}""");
        await host.AddAsync(Library(GoneType, "Casts"));
        await host.AddAsync(Library(GoneType, "More casts"));
        await host.AddAsync(Library(VideoTypeNames.Movies, "Movies"));
        await host.AddAsync(Library("zines", "Zines"));
        await host.AddAsync(new ImportSource { Type = Gone + ":shop", Name = "Open", SourceInstanceKey = "a", CreatedAt = T0 });
        await host.AddAsync(new ImportSource { Type = Gone + ":shop", Name = "Archived", SourceInstanceKey = "b", ArchivedAt = T0, CreatedAt = T0 });

        var outcome = await host.Deletion.CheckAsync(Gone, Ct);

        Assert.Equal((409, AddonInstallErrors.DataInUse), (outcome.Problem!.Status, outcome.Problem.Code));
        Assert.Equal(AddonInstallErrors.DataInUseText(2, 1, [GoneType]).Arguments, outcome.Problem.Text!.Arguments);
        Assert.Equal("problems.addon.data_in_use.counts", outcome.Problem.Text.Key);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_open_import_source_alone_keeps_the_data_in_use(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        await host.AddStateAsync(Gone);
        await host.AddAsync(new ImportSource { Type = Gone + ":shop", Name = "Open", SourceInstanceKey = "a", CreatedAt = T0 });

        var outcome = await host.Deletion.CheckAsync(Gone, Ct);

        Assert.Equal(AddonInstallErrors.DataInUseText(0, 1, []).Arguments, outcome.Problem!.Text!.Arguments);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Open_sources_of_a_reserved_type_count_for_their_addon_only(DatabaseKind kind)
    {
        const string Plex = AddonFixtures.PlexId;
        await using var host = await StartAsync(kind, postgres, s => s.UseFirstPartyBundle(WithoutPlex));
        var row = await host.AddStateAsync(Plex, contributes: """{"importSources":["plex"]}""");
        var other = await host.AddStateAsync(Gone);
        await host.AddAsync(new ImportSource { Type = "plex", Name = "Open", SourceInstanceKey = "a", CreatedAt = T0 });
        await host.AddAsync(new ImportSource { Type = "plex", Name = "Second", SourceInstanceKey = "b", CreatedAt = T0 });
        await host.AddAsync(new ImportSource { Type = "plex", Name = "Archived", SourceInstanceKey = "c", ArchivedAt = T0, CreatedAt = T0 });

        var inUse = await host.Deletion.CheckAsync(Plex, Ct);
        var otherAddon = await host.Deletion.CheckAsync(Gone, Ct);
        await using (var db = await host.ContextAsync())
            await db.ImportSources.ExecuteUpdateAsync(u => u.SetProperty(s => s.ArchivedAt, T0), Ct);
        var archived = await host.Deletion.CheckAsync(Plex, Ct);

        Assert.Equal((409, AddonInstallErrors.DataInUse), (inUse.Problem!.Status, inUse.Problem.Code));
        Assert.Equal(AddonInstallErrors.DataInUseText(0, 2, []).Arguments, inUse.Problem.Text!.Arguments);
        Assert.Equal(new AddonDataDeletionTarget(other.Id, Gone), otherAddon.Value);
        Assert.Equal(new AddonDataDeletionTarget(row.Id, Plex), archived.Value);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_row_without_contributes_counts_every_library_of_an_unregistered_type_and_names_the_types(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        await host.AddStateAsync(Gone, contributes: null);
        await host.AddAsync(Library("zines", "Zines"));
        await host.AddAsync(Library(GoneType, "Casts"));
        await host.AddAsync(Library(VideoTypeNames.Shows, "Shows"));

        var outcome = await host.Deletion.CheckAsync(Gone, Ct);

        Assert.Equal(AddonInstallErrors.DataInUseText(2, 0, [GoneType, "zines"]).Arguments, outcome.Problem!.Text!.Arguments);
    }
}
