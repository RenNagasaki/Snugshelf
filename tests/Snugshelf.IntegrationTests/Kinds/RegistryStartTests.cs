using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Startup;

namespace Snugshelf.IntegrationTests.Kinds;

/// <summary>The item kind registry of the host (D165): built at start from every handler, a conflict fails the start. Both providers.</summary>
public sealed class RegistryStartTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class ExtraHandler(string libraryType, IReadOnlyList<ItemKindDescriptor> kinds) : ILibraryTypeHandler
    {
        public string LibraryType => libraryType;

        public IReadOnlyList<ItemKindDescriptor> Kinds => kinds;

        public IdentityImpact SettingsAffectIdentity(JsonObject? oldSettings, JsonObject? newSettings) => IdentityImpact.None;

        public IdentityImpact ItemSettingsAffectIdentity(JsonObject? oldExtra, JsonObject? newExtra) => IdentityImpact.None;

        public ParsedMediaPath? ParsePath(string relativePath) => null;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Conflicting_descriptors_fail_the_start_naming_both_library_types(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        ILibraryTypeHandler[] extra =
        [
            new ExtraHandler("testfilms", [new(VideoKinds.Movie, ItemKindRole.Standalone, ItemKindFlags.Progress, ContentKind.Movie)]),
            new ExtraHandler("testschnipsel", [new(VideoKinds.Movie, ItemKindRole.Standalone, ItemKindFlags.FillerCapable, null)]),
        ];

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TestHost.StartAsync(db.Root, db.Settings(), Ct, extraLibraryTypes: extra));

        Assert.Equal("Item kind 'movie' is registered with different descriptors by library types 'movies' and 'testfilms'.", error.Message);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_same_descriptor_from_another_library_type_is_accepted(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);

        await using var host = await TestHost.StartAsync(db.Root, db.Settings(), Ct,
            extraLibraryTypes: [new ExtraHandler("testfilms", [VideoKindDescriptors.Movie])]);

        Assert.Equal(ExitCodes.Ok, host.ExitCode);
        var kinds = host.Services.GetRequiredService<IItemKinds>();
        Assert.Equal([VideoKinds.Movie, VideoKinds.Show, VideoKinds.Season, VideoKinds.Episode, VideoKinds.Clip], kinds.All);
        Assert.Equal([VideoKindDescriptors.Movie], kinds.ForLibraryType("testfilms"));
        Assert.Equal(["clips", "movies", "testfilms"], kinds.LibraryTypesWith(ItemKindRole.Standalone));
        Assert.Equal(["movies", "shows", "testfilms"], kinds.LibraryTypesWith(ItemKindFlags.Listed));
    }
}
