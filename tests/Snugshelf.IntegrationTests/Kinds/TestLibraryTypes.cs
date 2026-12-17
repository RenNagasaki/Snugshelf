using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Kinds;

/// <summary>
/// Three library types with their own kind names and the roles, flags and content kinds of video (D165 role proof):
/// <c>testfilms</c> (<c>film</c>), <c>testserien</c> (<c>serie</c>, <c>staffel</c>, <c>folge</c>) and <c>testschnipsel</c>
/// (<c>schnipsel</c>). Their path parsers follow the folder conventions of movies, shows and clips with their own kinds.
/// </summary>
internal static class TestLibraryTypes
{
    public const string Films = "testfilms";
    public const string Serien = "testserien";
    public const string Schnipsel = "testschnipsel";

    public static readonly ItemKind Film = ItemKind.Parse("film");
    public static readonly ItemKind Serie = ItemKind.Parse("serie");
    public static readonly ItemKind Staffel = ItemKind.Parse("staffel");
    public static readonly ItemKind Folge = ItemKind.Parse("folge");
    public static readonly ItemKind SchnipselKind = ItemKind.Parse("schnipsel");

    public static readonly ItemKindDescriptor FilmDescriptor =
        new(Film, ItemKindRole.Standalone, ItemKindFlags.Progress | ItemKindFlags.Listed, ContentKind.Movie);

    public static readonly ItemKindDescriptor SerieDescriptor = new(Serie, ItemKindRole.Series, ItemKindFlags.Listed, ContentKind.Series);

    public static readonly ItemKindDescriptor StaffelDescriptor = new(Staffel, ItemKindRole.SeriesGroup, ItemKindFlags.Listed, null);

    public static readonly ItemKindDescriptor FolgeDescriptor =
        new(Folge, ItemKindRole.SeriesEntry, ItemKindFlags.Progress | ItemKindFlags.Listed, null);

    public static readonly ItemKindDescriptor SchnipselDescriptor = new(SchnipselKind, ItemKindRole.Standalone, ItemKindFlags.FillerCapable, null);

    public static IReadOnlyList<ILibraryTypeHandler> Handlers { get; } =
    [
        new Handler(Films, [FilmDescriptor], new MoviesHandler(), new() { [VideoKinds.Movie] = Film }),
        new Handler(Serien, [SerieDescriptor, StaffelDescriptor, FolgeDescriptor], new ShowsHandler(),
            new() { [VideoKinds.Show] = Serie, [VideoKinds.Season] = Staffel, [VideoKinds.Episode] = Folge }),
        new Handler(Schnipsel, [SchnipselDescriptor], new ClipsHandler(), new() { [VideoKinds.Clip] = SchnipselKind }),
    ];

    /// <summary>For rigs that only take a service callback: registers <see cref="Handlers"/> as <c>TestHost</c>'s <c>extraLibraryTypes</c> does.</summary>
    public static void AddTo(IServiceCollection services)
    {
        foreach (var handler in Handlers)
            services.AddSingleton(handler);
    }

    /// <summary>
    /// An <see cref="ItemHost"/> whose host has <see cref="Handlers"/> as extra library types, with test sign-in and the
    /// acting admin as a real user row.
    /// </summary>
    public static async Task<ItemHost> StartAsync(DatabaseKind kind, PostgresFixture postgres, Action<IServiceCollection>? services = null)
    {
        var ct = TestContext.Current.CancellationToken;
        var db = await TestDatabase.CreateAsync(kind, postgres, ct);
        var host = await TestHost.StartAsync(db.Root, db.Settings(), ct, s =>
        {
            s.AddTestAuth();
            services?.Invoke(s);
        }, Handlers);
        Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
        var running = new ItemHost(db, host);
        await using var context = await running.ContextAsync();
        context.Users.Add(new User { Id = running.AdminId, Name = "admin", NameKey = "admin", Role = UserRole.Admin, CreatedAt = DateTimeOffset.UtcNow });
        await context.SaveChangesAsync(ct);
        return running;
    }

    /// <summary>The video parser of the same folder conventions, its kinds swapped for the test kinds.</summary>
    private sealed class Handler(string libraryType, IReadOnlyList<ItemKindDescriptor> kinds, ILibraryTypeHandler conventions,
        Dictionary<ItemKind, ItemKind> rename) : ILibraryTypeHandler
    {
        public string LibraryType => libraryType;

        public IReadOnlyList<ItemKindDescriptor> Kinds => kinds;

        public IdentityImpact SettingsAffectIdentity(JsonObject? oldSettings, JsonObject? newSettings) => IdentityImpact.None;

        public IdentityImpact ItemSettingsAffectIdentity(JsonObject? oldExtra, JsonObject? newExtra) => IdentityImpact.None;

        public ParsedMediaPath? ParsePath(string relativePath) => conventions.ParsePath(relativePath) is { } parsed
            ? parsed with { Hierarchy = [.. parsed.Hierarchy.Select(level => level with { Kind = rename[level.Kind] })] }
            : null;
    }
}
