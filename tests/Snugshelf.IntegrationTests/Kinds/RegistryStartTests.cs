using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Startup;

namespace Snugshelf.IntegrationTests.Kinds;

/// <summary>
/// The item kind registry of the host (D165, D168): frozen right after start step 8a from every library type, a built-in
/// conflict stops the start with <see cref="ExitCodes.LibraryTypesInvalid"/>. Both providers.
/// </summary>
public sealed class RegistryStartTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class ExtraType(string name, IReadOnlyList<KindDescriptor> kinds) : TestLibraryType
    {
        public override string Name => name;

        public override IReadOnlyList<KindDescriptor> Kinds => kinds;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Conflicting_built_in_descriptors_stop_the_start_with_the_library_types_exit_code(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        ILibraryType[] extra =
        [
            new ExtraType("testfilms", [new("movie", KindRole.Standalone, KindFlags.Progress, KindContent.Movie, Engines.VideoPlayer)]),
            new ExtraType("testschnipsel", [new("movie", KindRole.Standalone, KindFlags.FillerCapable, engine: Engines.VideoPlayer)]),
        ];

        await using var host = await TestHost.StartAsync(db.Root, db.Settings(), Ct, extraLibraryTypes: extra);

        Assert.Equal(ExitCodes.LibraryTypesInvalid, host.ExitCode);
        Assert.Contains("Item kind 'movie' is registered with different descriptors by library types 'movies' and 'testfilms'.", host.Messages, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_built_in_type_name_registered_twice_stops_the_start(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);

        await using var host = await TestHost.StartAsync(db.Root, db.Settings(), Ct, extraLibraryTypes: [new ExtraType("movies", [])]);

        Assert.Equal(ExitCodes.LibraryTypesInvalid, host.ExitCode);
        Assert.Contains("Library type 'movies' is registered twice.", host.Messages, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_same_descriptor_from_another_library_type_is_accepted(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);

        await using var host = await TestHost.StartAsync(db.Root, db.Settings(), Ct,
            extraLibraryTypes: [new ExtraType("testfilms", [VideoKindDescriptors.Movie])]);

        Assert.Equal(ExitCodes.Ok, host.ExitCode);
        var kinds = host.Services.GetRequiredService<IItemKinds>();
        var movie = new ItemKindDescriptor(VideoKinds.Movie, ItemKindRole.Standalone, ItemKindFlags.Progress | ItemKindFlags.Listed, ContentKind.Movie, Engines.VideoPlayer);
        Assert.Equal([VideoKinds.Movie, VideoKinds.Show, VideoKinds.Season, VideoKinds.Episode, VideoKinds.Clip], kinds.All);
        Assert.Equal([movie], kinds.ForLibraryType("testfilms"));
        Assert.Equal(["clips", "movies", "testfilms"], kinds.LibraryTypesWith(ItemKindRole.Standalone));
        Assert.Equal(["movies", "shows", "testfilms"], kinds.LibraryTypesWith(ItemKindFlags.Listed));
    }
}
