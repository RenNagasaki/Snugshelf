using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.YouTube;

namespace Snugshelf.IntegrationTests.Views.Golden;

/// <summary>
/// Golden views (plan 2026-12-20-m8-ext-library-types T0): every built-in route the view tests cover, built over the
/// fixed <see cref="GoldenScene"/> through <see cref="ViewTestKit.AssertRouteAsync"/> for all four catalogues, compared
/// with the committed fixtures in <c>Fixtures/</c> (one file per route). Seeded ids are written as <c>{name}</c> tokens.
/// <c>SNUGSHELF_UPDATE_FIXTURES=1</c> rewrites the fixtures. Both providers, the same fixtures. The catalogue routes
/// (plan 2026-12-20-m8-ext-metadata-catalogue T0) run on the scene with <see cref="GoldenCatalogue"/>, fixtures in
/// <c>Fixtures/Catalogue/</c>.
/// </summary>
public sealed partial class GoldenViewTests(PostgresFixture postgres)
{
    private const string UpdateVariable = "SNUGSHELF_UPDATE_FIXTURES";

    private static readonly JsonSerializerOptions FixtureJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly string[] SettingsTabs =
        ["account", "sections", "playback", "languages", "notifications", "appearance", "home", "sidebar", "devices", "api-keys", "self-import", "blocked", "export"];

    /// <summary>Route templates (<c>{name}</c> = a seeded id of <see cref="GoldenScene.Names"/>) and whether the admin views them instead of Jane.</summary>
    public static IReadOnlyList<(string Route, bool Admin)> Routes { get; } =
    [
        ("root", false),
        ("root", true),
        ("home?seed=7", false),
        ("surprise?seed=3&libraryId={lib-movies}", false),
        ("surprise?seed=3&libraryId={lib-private}", false),
        ("search", false),
        ("search?q=arri", false),
        ("search?q=verb", false),
        ("search?q=verb", true),
        .. new[] { "", "/start", "/shelf", "/collections", "/genres", "/browse", "/shelf?sort=year&desc=true&genre=Drama&watched=false" }
            .Select(tab => ("library/{lib-movies}" + tab, false)),
        .. new[] { "", "/start", "/shelf", "/collections", "/genres" }.Select(tab => ("library/{lib-shows}" + tab, false)),
        ("library/{lib-youtube}", false),
        ("addon/snugshelf.youtube/library/{lib-youtube}/videos", false),
        ("addon/snugshelf.youtube/library/{lib-youtube}/channel/" + YouTubeHosts.ChannelA, false),
        ("addon/snugshelf.youtube/library/{lib-youtube}/playlist/PLmine", false),
        ("item/{arrival}", false),
        ("item/{arrival}/review", false),
        ("item/{arrival}/recommend", false),
        ("item/{dune}", false),
        ("item/{hidden-movie}", true),
        ("item/{dark}", false),
        ("item/{dark-s0}", false),
        ("item/{dark-s1}", false),
        ("item/{dark-s0e1}", false),
        ("item/{dark-s1e2}", false),
        ("item/{clip}", false),
        ("person/{amy-adams}", false),
        ("collection/{collection}", false),
        ("playlists", false),
        ("playlist/{playlist}", false),
        ("watchlist", false),
        ("favorites", false),
        ("keeps", false),
        ("history", false),
        ("notifications", false),
        ("requests", false),
        ("settings", false),
        .. SettingsTabs.Select(tab => ("settings/" + tab, false)),
        ("addon/snugshelf.youtube/settings/youtube", false),
        ("settings/account", true),
        ("link", false),
        ("about", false),
        ("livetv", false),
        ("livetv", true),
        ("livetv/guide", true),
        ("livetv/channels", false),
        ("livetv/channels", true),
        ("livetv/channels/{channel}", true),
        ("livetv/channels/{channel}/schedule", true),
    ];

    /// <summary>The Discover and Stoebern documents and the person titles, over the scene with TMDB and AniList answers.</summary>
    public static IReadOnlyList<(string Route, bool Admin)> CatalogueRoutes { get; } =
    [
        ("root", false),
        ("discover", false),
        ("discover/movie/tmdb:" + GoldenCatalogue.ArrivalTmdb, false),
        ("discover/show/tmdb:" + GoldenCatalogue.DarkTmdb, false),
        ("discover/show/tmdb:" + GoldenCatalogue.SeveranceTmdb, false),
        ("library/{lib-movies}/browse", false),
        ("library/{lib-shows}/browse", false),
        ("library/{lib-anime}/browse", false),
        ("person/{amy-adams}", false),
    ];

    internal static string FixtureDirectory =>
        Path.Combine(RepoRoot(), "tests", "Snugshelf.IntegrationTests", "Views", "Golden", "Fixtures");

    private static string CatalogueFixtureDirectory => Path.Combine(FixtureDirectory, "Catalogue");

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_built_in_route_resolves_to_its_committed_fixture_in_every_catalogue(DatabaseKind kind)
    {
        await using var scene = await GoldenScene.StartAsync(kind, postgres);
        await CompareAsync(scene.Kit, scene.Names, scene.Jane, scene.Admin, Routes, FixtureDirectory, kind);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_catalogue_route_resolves_to_its_committed_fixture_in_every_catalogue(DatabaseKind kind)
    {
        await using var scene = await GoldenScene.StartAsync(kind, postgres, catalogue: true);
        await CompareAsync(scene.Kit, scene.Names, scene.Jane, scene.Admin, CatalogueRoutes, CatalogueFixtureDirectory, kind);
    }

    /// <summary>
    /// Builds every route of <paramref name="routes"/> as <paramref name="jane"/> (or <paramref name="admin"/>) through the
    /// kit and compares it with its fixture in <paramref name="directory"/>; <paramref name="names"/> tokenizes seeded ids.
    /// </summary>
    internal static async Task CompareAsync(ViewTestKit kit, IReadOnlyDictionary<Guid, string> names, KitUser jane, KitUser admin,
        IReadOnlyList<(string Route, bool Admin)> routes, string directory, DatabaseKind kind)
    {
        var tokens = names.ToDictionary(p => p.Value, p => p.Key.ToString(), StringComparer.Ordinal);
        var update = Environment.GetEnvironmentVariable(UpdateVariable) == "1";
        var failures = new List<string>();
        var expectedFiles = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (template, isAdmin) in routes)
        {
            var route = TokenPattern().Replace(template, m => tokens[m.Groups[1].Value]);
            var documents = await kit.AssertRouteAsync(route, isAdmin ? admin : jane);
            var fixture = new JsonObject
            {
                ["route"] = template,
                ["user"] = isAdmin ? "admin" : "jane",
                ["documents"] = new JsonObject(documents.OrderBy(d => d.Key).Select(d => KeyValuePair.Create(d.Key.ToString(), (JsonNode?)d.Value.DeepClone()))),
            };
            NormalizePrograms(fixture);
            var actual = Normalize(fixture.ToJsonString(FixtureJson), names) + "\n";
            var file = Path.Combine(directory, FileName(template, isAdmin));
            expectedFiles.Add(Path.GetFileName(file));
            if (update)
            {
                Directory.CreateDirectory(directory);
                await File.WriteAllTextAsync(file, actual, TestContext.Current.CancellationToken);
                continue;
            }
            if (!File.Exists(file))
            {
                failures.Add($"{template} ({(isAdmin ? "admin" : "jane")}): {Path.GetFileName(file)} is missing");
                continue;
            }
            var expected = (await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken)).ReplaceLineEndings("\n");
            if (!string.Equals(expected, actual, StringComparison.Ordinal))
                failures.Add($"{template} ({(isAdmin ? "admin" : "jane")}): {FirstDifference(expected, actual)}");
        }

        var stale = Directory.Exists(directory)
            ? Directory.GetFiles(directory, "*.json").Select(Path.GetFileName).Where(f => !expectedFiles.Contains(f!)).ToList()
            : [];
        if (update)
        {
            foreach (var file in stale)
                File.Delete(Path.Combine(directory, file!));
            stale.Clear();
        }
        failures.AddRange(stale.Select(f => $"{f} belongs to no route"));
        Assert.True(failures.Count == 0,
            $"{failures.Count} golden view(s) differ ({kind}); if the change is intended, rewrite them with {UpdateVariable}=1:{Environment.NewLine}"
            + string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// Seeded ids become <c>{name}</c>; any other id (rows the server creates, such as images or notifications) becomes
    /// <c>{id-n}</c> in the order of first appearance in the fixture.
    /// </summary>
    private static string Normalize(string json, IReadOnlyDictionary<Guid, string> names)
    {
        var others = new Dictionary<Guid, string>();
        // The key id and MAC of a signed image token come from the database's random signing key; user and window stay.
        json = ImageTokenPattern().Replace(json, "$1.{kid}.{mac}");
        return GuidPattern().Replace(json, m =>
        {
            var id = Guid.Parse(m.Value);
            if (names.TryGetValue(id, out var name))
                return "{" + name + "}";
            if (!others.TryGetValue(id, out var other))
                others[id] = other = "{id-" + (others.Count + 1) + "}";
            return other;
        });
    }

    /// <summary>
    /// Live TV program ids are database keys of rows the schedule materializes in the background, so their values
    /// depend on the provider and the timing; each distinct one becomes <c>{program-n}</c>.
    /// </summary>
    private static void NormalizePrograms(JsonNode root)
    {
        var ids = new Dictionary<long, string>();
        Walk(root);

        void Walk(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject obj:
                    if (obj["role"] is JsonValue && obj["startsAt"] is JsonValue && obj["id"] is JsonValue id && id.TryGetValue<long>(out var value))
                    {
                        if (!ids.TryGetValue(value, out var token))
                            ids[value] = token = "{program-" + (ids.Count + 1) + "}";
                        obj["id"] = token;
                    }
                    foreach (var (_, child) in obj.ToList())
                        Walk(child);
                    break;
                case JsonArray array:
                    foreach (var child in array)
                        Walk(child);
                    break;
            }
        }
    }

    private static string FileName(string template, bool admin)
    {
        var name = Regex.Replace(template.Replace("{", "", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal), "[^A-Za-z0-9.-]+", "_").Trim('_');
        return (admin ? "admin." : "") + name + ".json";
    }

    private static string FirstDifference(string expected, string actual)
    {
        var left = expected.Split('\n');
        var right = actual.Split('\n');
        for (var i = 0; i < Math.Max(left.Length, right.Length); i++)
        {
            var l = i < left.Length ? left[i] : "<end>";
            var r = i < right.Length ? right[i] : "<end>";
            if (!string.Equals(l, r, StringComparison.Ordinal))
                return $"line {i + 1}: expected '{l.Trim()}', got '{r.Trim()}'";
        }
        return "line endings differ";
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Snugshelf.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Snugshelf.slnx not found above the test output.");
    }

    [GeneratedRegex(@"\{([a-z0-9-]+)\}")]
    private static partial Regex TokenPattern();

    [GeneratedRegex(@"(st=i1\.[0-9a-f]+\.[0-9]+)\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+")]
    private static partial Regex ImageTokenPattern();

    [GeneratedRegex(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex GuidPattern();
}
