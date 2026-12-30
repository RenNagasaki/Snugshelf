using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Paths;
using Snugshelf.Data;
using Snugshelf.Data.Integrations;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Startup;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Migrations;

/// <summary>
/// Old-schema rows of the *arr and YouTube tables with known values (work package criteria 2 and 4), seeded into a
/// database rolled back to the migration before <c>NeutralCoreTables</c>: a Sonarr service with a standard and a 4K
/// default target, a Radarr service with one target, three holdings, one pending unmonitor of each kind, a request with
/// overrides and a chosen target, one without overrides, two YouTube states, and an armed <c>DeleteViaArr</c> rule on the
/// shows library. The API key is protected with the host's own key ring before the rollback, so a host started after
/// <see cref="MigrateAsync"/> still decrypts it.
/// </summary>
internal sealed class NeutralCoreTablesHarness : IDisposable
{
    public const string Migration = "_NeutralCoreTables";

    public const string PreviousMigration = "_CatalogueIds";

    public const string WebhookSecret = "harness-webhook-secret-0123456789abcdef";

    public static readonly DateTimeOffset T0 = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    private static readonly JsonSerializerOptions OldJson = new(JsonSerializerDefaults.Web);

    private NeutralCoreTablesHarness(TestDatabase database)
    {
        Database = database;
        TvFolder = Path.Combine(database.Root, "media", "tv");
        MoviesFolder = Path.Combine(database.Root, "media", "movies");
        SonarrMappings =
        [
            new PathMapping("/tv", TvFolder),
            new PathMapping("/media/Kinderfilme & Maerchen", "/srv/Kinderfilme & Maerchen"),
            new PathMapping("/anime", "/srv/Animé"),
        ];
        RadarrMappings = [new PathMapping("/movies", MoviesFolder)];
        // The holdings count as fresh for the 24-hour read cutoff of a host started on this database.
        HoldingsSyncedAt = new DateTimeOffset(DateTimeOffset.UtcNow.UtcTicks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, TimeSpan.Zero);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public TestDatabase Database { get; }

    public DatabaseKind Kind => Database.Kind;

    public string TvFolder { get; }

    public string MoviesFolder { get; }

    public DateTimeOffset HoldingsSyncedAt { get; }

    /// <summary>The API key <see cref="FakeArrHandler.ApiKey"/> as the host's protector wrote it into both services.</summary>
    public string ApiKeyEncrypted { get; private set; } = "";

    public Guid UserId { get; } = Guid.CreateVersion7();

    public Guid MoviesLibraryId { get; } = Guid.CreateVersion7();

    public Guid ShowsLibraryId { get; } = Guid.CreateVersion7();

    public Guid ArmedRuleId { get; } = Guid.CreateVersion7();

    public Guid SonarrId { get; } = Guid.CreateVersion7();

    public Guid RadarrId { get; } = Guid.CreateVersion7();

    public Guid SonarrStandardTargetId { get; } = Guid.CreateVersion7();

    public Guid Sonarr4KTargetId { get; } = Guid.CreateVersion7();

    public Guid RadarrTargetId { get; } = Guid.CreateVersion7();

    /// <summary>Radarr entry 42, tmdb 603.</summary>
    public Guid MovieHoldingId { get; } = Guid.CreateVersion7();

    /// <summary>Sonarr entry 7, tmdb 1399 and tvdb 121361, seasons 1 and 2.</summary>
    public Guid ShowHoldingId { get; } = Guid.CreateVersion7();

    /// <summary>Sonarr entry 8, only tvdb 999, season 1.</summary>
    public Guid TvdbOnlyHoldingId { get; } = Guid.CreateVersion7();

    public Guid MoviePendingId { get; } = Guid.CreateVersion7();

    public Guid EpisodePendingId { get; } = Guid.CreateVersion7();

    public Guid SeasonPendingId { get; } = Guid.CreateVersion7();

    public Guid SeriesPendingId { get; } = Guid.CreateVersion7();

    /// <summary>Movie tmdb 603, sent to Radarr (entry 42), target <see cref="RadarrTargetId"/>, overrides <see cref="Overrides"/>.</summary>
    public Guid OverridesRequestId { get; } = Guid.CreateVersion7();

    /// <summary>Show tmdb 1399, pending, target <see cref="SonarrStandardTargetId"/>, no overrides, not sent.</summary>
    public Guid PlainRequestId { get; } = Guid.CreateVersion7();

    public Guid WatchedStateId { get; } = Guid.CreateVersion7();

    public Guid PositionStateId { get; } = Guid.CreateVersion7();

    public IReadOnlyList<PathMapping> SonarrMappings { get; }

    public IReadOnlyList<PathMapping> RadarrMappings { get; }

    /// <summary>The <c>ExternalService.Settings</c> JSON the migration writes for the Sonarr service.</summary>
    public string SonarrSettings => ArrRows.ServiceSettings(true, Mappings(SonarrMappings));

    public string RadarrSettings => ArrRows.ServiceSettings(false, Mappings(RadarrMappings));

    public static OldTarget SonarrStandardTarget { get; } = new(
        4, "/tv", "[1,2]", AnimeTags: "[5]", SearchOnAdd: true, TagRequestsWithUser: true,
        """{"qualityProfileId":4,"rootFolderPath":"/tv","tags":[1,2],"seriesType":"standard","seasonFolders":true,"animeQualityProfileId":9,"animeRootFolderPath":"/anime","animeTags":[5],"searchOnAdd":true,"tagRequestsWithUser":true}""")
    {
        SeriesType = "Standard", SeasonFolders = true, AnimeQualityProfileId = 9, AnimeRootFolderPath = "/anime",
    };

    public static OldTarget Sonarr4KTarget { get; } = new(
        7, "/media/Kinderfilme & Maerchen", "[]", AnimeTags: "[]", SearchOnAdd: false, TagRequestsWithUser: false,
        """{"qualityProfileId":7,"rootFolderPath":"/media/Kinderfilme & Maerchen","tags":[],"seriesType":"daily","seasonFolders":false,"animeTags":[],"searchOnAdd":false,"tagRequestsWithUser":false}""")
    {
        SeriesType = "Daily", SeasonFolders = false,
    };

    public static OldTarget RadarrTarget { get; } = new(
        6, "/movies", "[3]", AnimeTags: "[]", SearchOnAdd: true, TagRequestsWithUser: false,
        """{"qualityProfileId":6,"rootFolderPath":"/movies","tags":[3],"minimumAvailability":"inCinemas","animeTags":[],"searchOnAdd":true,"tagRequestsWithUser":false}""")
    {
        MinimumAvailability = "InCinemas",
    };

    /// <summary>The <c>MediaRequest.TargetSettings</c> JSON the migration writes for <see cref="OverridesRequestId"/>.</summary>
    public const string Overrides = """{"qualityProfileId":9,"rootFolderPath":"/movies4k","tags":[3]}""";

    public const string MovieUnmonitor = """{"movieId":42}""";

    public const string EpisodeUnmonitor = """{"seriesId":7,"episodeIds":[70,71]}""";

    public const string SeasonUnmonitor = """{"seriesId":7,"seasonNumber":2,"episodeIds":[72]}""";

    public const string SeriesUnmonitor = """{"seriesId":8}""";

    /// <summary>The old *arr and YouTube tables and the request table, as the old schema holds them.</summary>
    public static IReadOnlyList<string> OldTables { get; } =
        ["ArrInstance", "ArrRequestTarget", "ArrLibraryEntry", "ArrUnmonitorPending", "YouTubeVideoState", "MediaRequest"];

    /// <summary>
    /// A database at the schema before <c>NeutralCoreTables</c> holding the rows above. Empty database: the harness rolls
    /// the migration back and seeds old-schema rows.
    /// </summary>
    public static async Task<NeutralCoreTablesHarness> SeedAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var database = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        var harness = new NeutralCoreTablesHarness(database);
        try
        {
            await harness.SeedOldRowsAsync();
            return harness;
        }
        catch
        {
            harness.Dispose();
            throw;
        }
    }

    /// <summary><see cref="SeedAsync"/> followed by <see cref="MigrateAsync"/>.</summary>
    public static async Task<NeutralCoreTablesHarness> MigratedAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var harness = await SeedAsync(kind, postgres);
        await harness.MigrateAsync();
        return harness;
    }

    public async Task MigrateAsync()
    {
        await using var db = Database.CreateContexts().CreateDbContext();
        await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
    }

    /// <summary>Rolls back to the migration before <c>NeutralCoreTables</c>.</summary>
    public async Task RollBackAsync()
    {
        await using var db = Database.CreateContexts().CreateDbContext();
        await db.GetService<IMigrator>().MigrateAsync(MigrationBefore(db, Migration), cancellationToken: Ct);
    }

    /// <summary>
    /// An *arr test host on the migrated database (<see cref="FakeArrHandler"/>, test auth, test admin). The library sync
    /// loop stays frozen unless <paramref name="librarySync"/> is set, so it never rewrites the carried-over holdings.
    /// </summary>
    public Task<ArrTestHost> StartHostAsync(Action<IServiceCollection>? configure = null, bool librarySync = false) =>
        ArrTestHost.StartOnAsync(Database, configure, librarySync);

    /// <summary>The id of the migration right before the one ending in <paramref name="migration"/>.</summary>
    public static string MigrationBefore(SnugshelfDbContext db, string migration)
    {
        ArgumentNullException.ThrowIfNull(db);
        var migrations = db.Database.GetMigrations().ToList();
        return migrations[migrations.FindIndex(m => m.EndsWith(migration, StringComparison.Ordinal)) - 1];
    }

    /// <summary>Every row of a table as <c>column=value</c> text, columns by name, rows by <c>Id</c>.</summary>
    public static async Task<List<string>> RowsAsync(SnugshelfDbContext db, string table)
    {
        ArgumentNullException.ThrowIfNull(db);
        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync(Ct);
        try
        {
            await using DbCommand command = connection.CreateCommand();
            command.CommandText = $"""SELECT * FROM "{table}" ORDER BY "Id" """;
            await using var reader = await command.ExecuteReaderAsync(Ct);
            var order = Enumerable.Range(0, reader.FieldCount).OrderBy(reader.GetName, StringComparer.Ordinal).ToList();
            var rows = new List<string>();
            while (await reader.ReadAsync(Ct))
                rows.Add(string.Join("|", order.Select(i => $"{reader.GetName(i)}={Text(reader.IsDBNull(i) ? null : reader.GetValue(i))}")));
            return rows;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static string Text(object? value) => value switch
    {
        null => "<null>",
        DateTime at => at.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset at => at.ToString("O", CultureInfo.InvariantCulture),
        string text => text.ToUpperInvariant() == text && Guid.TryParse(text, out var id) ? id.ToString() : text,
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
    };

    private async Task SeedOldRowsAsync()
    {
        await using (var host = await Database.StartHostAsync(Ct))
        {
            Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
            ApiKeyEncrypted = ArrRows.ProtectApiKey(host.Services, FakeArrHandler.ApiKey);
        }

        await RollBackAsync();
        await using var db = Database.CreateContexts().CreateDbContext();
        Directory.CreateDirectory(TvFolder);
        Directory.CreateDirectory(MoviesFolder);
        db.Users.Add(new User { Id = UserId, Name = "Anna", NameKey = User.NormalizeName("Anna"), CanRequest = true, CreatedAt = T0 });
        db.Libraries.AddRange(
            new Library { Id = MoviesLibraryId, Name = "Movies", Type = VideoTypeNames.Movies, CreatedAt = T0 },
            new Library { Id = ShowsLibraryId, Name = "Shows", Type = VideoTypeNames.Shows, CreatedAt = T0 });
        db.LibraryFolders.AddRange(
            new LibraryFolder { LibraryId = MoviesLibraryId, Path = MoviesFolder },
            new LibraryFolder { LibraryId = ShowsLibraryId, Path = TvFolder });
        db.CleanupRules.Add(new CleanupRule
        {
            Id = ArmedRuleId, Name = "Old shows", NameKey = User.NormalizeName("Old shows"), DryRun = false, ArmedAt = T0, GraceDays = 7,
            Action = CleanupAction.DeleteViaManager, Scope = CleanupScope.Show,
            Conditions = CleanupConditions.Write(And(AddedOver(30))),
            CreatedAt = T0, ChangedAt = T0,
        });
        db.CleanupRuleLibraries.Add(new CleanupRuleLibrary { RuleId = ArmedRuleId, LibraryId = ShowsLibraryId });
        await db.SaveChangesAsync(Ct);

        await InsertAsync(db, "ArrInstance", new()
        {
            ["Id"] = SonarrId, ["Kind"] = "Sonarr", ["Name"] = "Sonarr", ["BaseUrl"] = "http://sonarr.test/base", ["ApiKeyEncrypted"] = ApiKeyEncrypted,
            ["PathMappings"] = JsonSerializer.Serialize(SonarrMappings, OldJson), ["RemoveEntryAfterDelete"] = true,
            ["WebhookSecretHash"] = ServiceWebhookSecrets.Hash(WebhookSecret), ["CreatedAt"] = T0, ["Version"] = 3L,
        });
        await InsertAsync(db, "ArrInstance", new()
        {
            ["Id"] = RadarrId, ["Kind"] = "Radarr", ["Name"] = "Radarr", ["BaseUrl"] = "http://radarr.test", ["ApiKeyEncrypted"] = ApiKeyEncrypted,
            ["PathMappings"] = JsonSerializer.Serialize(RadarrMappings, OldJson), ["RemoveEntryAfterDelete"] = false, ["CreatedAt"] = T0,
            ["Version"] = 1L,
        });
        await InsertTargetAsync(db, SonarrStandardTargetId, SonarrId, "Sonarr", "Sonarr HD", is4K: false, SonarrStandardTarget, version: 2L);
        await InsertTargetAsync(db, Sonarr4KTargetId, SonarrId, "Sonarr", "Sonarr 4K", is4K: true, Sonarr4KTarget, version: 1L);
        await InsertTargetAsync(db, RadarrTargetId, RadarrId, "Radarr", "Radarr HD", is4K: false, RadarrTarget, version: 5L);

        await InsertHoldingAsync(db, MovieHoldingId, RadarrId, 42, "Movie", "603", null, 6, null);
        await InsertHoldingAsync(db, ShowHoldingId, SonarrId, 7, "Show", "1399", "121361", 4, "[1,2]");
        await InsertHoldingAsync(db, TvdbOnlyHoldingId, SonarrId, 8, "Show", null, "999", 7, "[1]");

        await InsertPendingAsync(db, MoviePendingId, RadarrId, "Movie", MovieUnmonitor, MoviesLibraryId, attempts: 0, lastError: null);
        await InsertPendingAsync(db, EpisodePendingId, SonarrId, "Episode", EpisodeUnmonitor, ShowsLibraryId, attempts: 2, lastError: "timeout");
        await InsertPendingAsync(db, SeasonPendingId, SonarrId, "Season", SeasonUnmonitor, ShowsLibraryId, attempts: 0, lastError: null);
        await InsertPendingAsync(db, SeriesPendingId, SonarrId, "Series", SeriesUnmonitor, null, attempts: 1, lastError: null);

        await InsertAsync(db, "MediaRequest", new()
        {
            ["Id"] = OverridesRequestId, ["UserId"] = UserId, ["Kind"] = "Movie", ["CatalogueProvider"] = "tmdb", ["CatalogueKey"] = "603",
            ["Title"] = "Matrix", ["Year"] = 1999, ["Is4K"] = false, ["Status"] = "Sent", ["TargetId"] = RadarrTargetId,
            ["QualityProfileId"] = 9, ["RootFolderPath"] = "/movies4k",
            ["Tags"] = "[3]", ["ArrInstanceId"] = RadarrId, ["ArrEntryId"] = 42, ["CreatedAt"] = T0,
            ["SentAt"] = T0, ["Version"] = 2L,
        });
        await InsertAsync(db, "MediaRequest", new()
        {
            ["Id"] = PlainRequestId, ["UserId"] = UserId, ["Kind"] = "Show", ["CatalogueProvider"] = "tmdb", ["CatalogueKey"] = "1399",
            ["AlternateIds"] = """{"tvdb":"121361"}""", ["Title"] = "Thrones", ["Is4K"] = false, ["Status"] = "Pending",
            ["TargetId"] = SonarrStandardTargetId, ["CreatedAt"] = T0, ["Version"] = 1L,
        });

        await InsertAsync(db, "YouTubeVideoState", new()
        {
            ["Id"] = WatchedStateId, ["UserId"] = UserId, ["VideoId"] = "dQw4w9WgXcQ", ["WatchedAt"] = T0, ["PositionSeconds"] = 212,
            ["UpdatedAt"] = T0,
        });
        await InsertAsync(db, "YouTubeVideoState", new()
        {
            ["Id"] = PositionStateId, ["UserId"] = UserId, ["VideoId"] = "AAAAAAAAAA1", ["PositionSeconds"] = 30, ["UpdatedAt"] = T0.AddHours(1),
        });
    }

    private Task InsertTargetAsync(SnugshelfDbContext db, Guid id, Guid instanceId, string kind, string name, bool is4K, OldTarget target, long version)
    {
        var values = new Dictionary<string, object>
        {
            ["Id"] = id, ["ArrInstanceId"] = instanceId, ["Kind"] = kind, ["Name"] = name, ["Is4K"] = is4K, ["IsDefault"] = true,
            ["QualityProfileId"] = target.QualityProfileId, ["RootFolderPath"] = target.RootFolderPath, ["Tags"] = target.Tags,
            ["AnimeTags"] = target.AnimeTags, ["SearchOnAdd"] = target.SearchOnAdd,
            ["TagRequestsWithUser"] = target.TagRequestsWithUser, ["CreatedAt"] = T0, ["Version"] = version,
        };
        if (target.MinimumAvailability is { } availability)
            values["MinimumAvailability"] = availability;
        if (target.SeriesType is { } seriesType)
            values["SeriesType"] = seriesType;
        if (target.SeasonFolders is { } seasonFolders)
            values["SeasonFolders"] = seasonFolders;
        if (target.AnimeQualityProfileId is { } animeProfile)
            values["AnimeQualityProfileId"] = animeProfile;
        if (target.AnimeRootFolderPath is { } animeRoot)
            values["AnimeRootFolderPath"] = animeRoot;
        return InsertAsync(db, "ArrRequestTarget", values);
    }

    private Task InsertHoldingAsync(
        SnugshelfDbContext db, Guid id, Guid instanceId, int entryId, string kind, string? tmdbId, string? tvdbId, int qualityProfileId, string? heldSeasons)
    {
        var values = new Dictionary<string, object>
        {
            ["Id"] = id, ["ArrInstanceId"] = instanceId, ["EntryId"] = entryId, ["Kind"] = kind, ["QualityProfileId"] = qualityProfileId,
            ["SyncedAt"] = HoldingsSyncedAt,
        };
        if (tmdbId is not null)
            values["TmdbId"] = tmdbId;
        if (tvdbId is not null)
            values["TvdbId"] = tvdbId;
        if (heldSeasons is not null)
            values["HeldSeasons"] = heldSeasons;
        return InsertAsync(db, "ArrLibraryEntry", values);
    }

    private Task InsertPendingAsync(
        SnugshelfDbContext db, Guid id, Guid instanceId, string kind, string payload, Guid? libraryId, int attempts, string? lastError)
    {
        var values = new Dictionary<string, object>
        {
            ["Id"] = id, ["ArrInstanceId"] = instanceId, ["Kind"] = kind, ["ArrIds"] = payload, ["CreatedAt"] = T0, ["Attempts"] = attempts,
        };
        if (libraryId is { } library)
            values["LibraryId"] = library;
        if (lastError is not null)
            values["LastError"] = lastError;
        return InsertAsync(db, "ArrUnmonitorPending", values);
    }

    private Task InsertAsync(SnugshelfDbContext db, string table, Dictionary<string, object> values) =>
        OldSchemaRows.InsertAsync(db, Kind, table, values, Ct);

    private static ArrMapping[] Mappings(IReadOnlyList<PathMapping> mappings) => [.. mappings.Select(m => new ArrMapping(m.From, m.To))];

    public void Dispose() => Database.Dispose();
}

/// <summary>
/// The columns of an old <c>ArrRequestTarget</c> row, tags as their JSON text, with <paramref name="Settings"/>, the
/// <c>ExternalServiceTarget.Settings</c> JSON the migration writes for it.
/// </summary>
internal sealed record OldTarget(
    int QualityProfileId, string RootFolderPath, string Tags, string AnimeTags, bool SearchOnAdd, bool TagRequestsWithUser, string Settings)
{
    public string? MinimumAvailability { get; init; }

    public string? SeriesType { get; init; }

    public bool? SeasonFolders { get; init; }

    public int? AnimeQualityProfileId { get; init; }

    public string? AnimeRootFolderPath { get; init; }
}
