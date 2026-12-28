using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.LibraryTypes;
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
using ClipsType = Snugshelf.Addons.Video.ClipsType;
using MoviesType = Snugshelf.Addons.Video.MoviesType;
using ShowsType = Snugshelf.Addons.Video.ShowsType;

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

    public static readonly KindDescriptor FilmDescriptor =
        new(Film.Value, KindRole.Standalone, KindFlags.Progress | KindFlags.Listed, KindContent.Movie, Engines.VideoPlayer);

    public static readonly KindDescriptor SerieDescriptor = new(Serie.Value, KindRole.Series, KindFlags.Listed, KindContent.Series);

    public static readonly KindDescriptor StaffelDescriptor = new(Staffel.Value, KindRole.SeriesGroup, KindFlags.Listed);

    public static readonly KindDescriptor FolgeDescriptor =
        new(Folge.Value, KindRole.SeriesEntry, KindFlags.Progress | KindFlags.Listed, engine: Engines.VideoPlayer);

    public static readonly KindDescriptor SchnipselDescriptor = new(SchnipselKind.Value, KindRole.Standalone, KindFlags.FillerCapable, engine: Engines.VideoPlayer);

    public static IReadOnlyList<ILibraryType> Types { get; } =
    [
        new TestType(Films, [FilmDescriptor], new MoviesType(), new() { [VideoKinds.Movie.Value] = Film.Value }),
        new TestType(Serien, [SerieDescriptor, StaffelDescriptor, FolgeDescriptor], new ShowsType(),
            new() { [VideoKinds.Show.Value] = Serie.Value, [VideoKinds.Season.Value] = Staffel.Value, [VideoKinds.Episode.Value] = Folge.Value }),
        new TestType(Schnipsel, [SchnipselDescriptor], new ClipsType(), new() { [VideoKinds.Clip.Value] = SchnipselKind.Value }),
    ];

    /// <summary>For rigs that only take a service callback: registers <see cref="Types"/> as <c>TestHost</c>'s <c>extraLibraryTypes</c> does.</summary>
    public static void AddTo(IServiceCollection services)
    {
        foreach (var type in Types)
            services.AddSingleton(type);
    }

    /// <summary>
    /// An <see cref="ItemHost"/> whose host has <see cref="Types"/> as extra library types, with test sign-in and the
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
        }, Types);
        Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
        var running = new ItemHost(db, host);
        await using var context = await running.ContextAsync();
        context.Users.Add(new User { Id = running.AdminId, Name = "admin", NameKey = "admin", Role = UserRole.Admin, CreatedAt = DateTimeOffset.UtcNow });
        await context.SaveChangesAsync(ct);
        return running;
    }

    /// <summary>The video parser of the same folder conventions, its kinds swapped for the test kinds.</summary>
    private sealed class TestType(string name, IReadOnlyList<KindDescriptor> kinds, ILibraryType conventions,
        Dictionary<string, string> rename) : ILibraryType
    {
        public string Name => name;

        public IReadOnlyList<KindDescriptor> Kinds => kinds;

        public bool HasFolders => true;

        public bool HasItems => true;

        public ParsedPath? ParsePath(string relativePath) => conventions.ParsePath(relativePath) is { } parsed
            ? new ParsedPath([.. parsed.Levels.Select(l => new ParsedLevel(rename[l.Kind], l.Title, l.Year, l.IndexNumber, l.IndexNumberEnd,
                l.ParentIndexNumber, l.ExternalIds, l.Extra))], parsed.AnchorKey, parsed.VersionName, parsed.PartNumber, parsed.StackKey)
            : null;

        public SettingsImpact LibrarySettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

        public SettingsImpact ItemSettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

        public SettingsProblem? ValidateLibrarySettings(JsonObject settings) => null;

        public SettingsProblem? ValidateItemSettings(string kind, JsonObject settings) => null;
    }
}
