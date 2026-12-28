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
using Snugshelf.Integrations.Arr;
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

    public ArrServiceSettings SonarrSettings => new() { PathMappings = SonarrMappings, RemoveEntryAfterDelete = true };

    public ArrServiceSettings RadarrSettings => new() { PathMappings = RadarrMappings, RemoveEntryAfterDelete = false };

    public static ArrTargetSettings SonarrStandardSettings { get; } = new()
    {
        QualityProfileId = 4, RootFolderPath = "/tv", Tags = [1, 2], SeriesType = ArrSeriesType.Standard, SeasonFolders = true,
        AnimeQualityProfileId = 9, AnimeRootFolderPath = "/anime", AnimeTags = [5], SearchOnAdd = true, TagRequestsWithUser = true,
    };

    public static ArrTargetSettings Sonarr4KSettings { get; } = new()
    {
        QualityProfileId = 7, RootFolderPath = "/media/Kinderfilme & Maerchen", Tags = [], SeriesType = ArrSeriesType.Daily, SeasonFolders = false,
        AnimeTags = [], SearchOnAdd = false, TagRequestsWithUser = false,
    };

    public static ArrTargetSettings RadarrTargetSettings { get; } = new()
    {
        QualityProfileId = 6, RootFolderPath = "/movies", Tags = [3], MinimumAvailability = ArrMinimumAvailability.InCinemas, AnimeTags = [],
        SearchOnAdd = true,
    };

    public static ArrRequestOverrides Overrides { get; } = new() { QualityProfileId = 9, RootFolderPath = "/movies4k", Tags = [3] };

    public static ArrUnmonitorIds MovieUnmonitor { get; } = new(MovieId: 42);

    public static ArrUnmonitorIds EpisodeUnmonitor { get; } = new(SeriesId: 7, EpisodeIds: [70, 71]);

    public static ArrUnmonitorIds SeasonUnmonitor { get; } = new(SeriesId: 7, SeasonNumber: 2, EpisodeIds: [72]);

    public static ArrUnmonitorIds SeriesUnmonitor { get; } = new(SeriesId: 8);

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
            ApiKeyEncrypted = host.Services.GetRequiredService<ArrSecrets>().ProtectApiKey(FakeArrHandler.ApiKey);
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
        await InsertTargetAsync(db, SonarrStandardTargetId, SonarrId, "Sonarr", "Sonarr HD", is4K: false, SonarrStandardSettings, version: 2L);
        await InsertTargetAsync(db, Sonarr4KTargetId, SonarrId, "Sonarr", "Sonarr 4K", is4K: true, Sonarr4KSettings, version: 1L);
        await InsertTargetAsync(db, RadarrTargetId, RadarrId, "Radarr", "Radarr HD", is4K: false, RadarrTargetSettings, version: 5L);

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
            ["QualityProfileId"] = Overrides.QualityProfileId!.Value, ["RootFolderPath"] = Overrides.RootFolderPath!,
            ["Tags"] = JsonSerializer.Serialize(Overrides.Tags), ["ArrInstanceId"] = RadarrId, ["ArrEntryId"] = 42, ["CreatedAt"] = T0,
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

    private Task InsertTargetAsync(SnugshelfDbContext db, Guid id, Guid instanceId, string kind, string name, bool is4K, ArrTargetSettings settings, long version)
    {
        var values = new Dictionary<string, object>
        {
            ["Id"] = id, ["ArrInstanceId"] = instanceId, ["Kind"] = kind, ["Name"] = name, ["Is4K"] = is4K, ["IsDefault"] = true,
            ["QualityProfileId"] = settings.QualityProfileId, ["RootFolderPath"] = settings.RootFolderPath, ["Tags"] = JsonSerializer.Serialize(settings.Tags),
            ["AnimeTags"] = JsonSerializer.Serialize(settings.AnimeTags), ["SearchOnAdd"] = settings.SearchOnAdd,
            ["TagRequestsWithUser"] = settings.TagRequestsWithUser, ["CreatedAt"] = T0, ["Version"] = version,
        };
        if (settings.MinimumAvailability is { } availability)
            values["MinimumAvailability"] = availability.ToString();
        if (settings.SeriesType is { } seriesType)
            values["SeriesType"] = seriesType.ToString();
        if (settings.SeasonFolders is { } seasonFolders)
            values["SeasonFolders"] = seasonFolders;
        if (settings.AnimeQualityProfileId is { } animeProfile)
            values["AnimeQualityProfileId"] = animeProfile;
        if (settings.AnimeRootFolderPath is { } animeRoot)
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
        SnugshelfDbContext db, Guid id, Guid instanceId, string kind, ArrUnmonitorIds ids, Guid? libraryId, int attempts, string? lastError)
    {
        var values = new Dictionary<string, object>
        {
            ["Id"] = id, ["ArrInstanceId"] = instanceId, ["Kind"] = kind, ["ArrIds"] = ids.Write(), ["CreatedAt"] = T0, ["Attempts"] = attempts,
        };
        if (libraryId is { } library)
            values["LibraryId"] = library;
        if (lastError is not null)
            values["LastError"] = lastError;
        return InsertAsync(db, "ArrUnmonitorPending", values);
    }

    private Task InsertAsync(SnugshelfDbContext db, string table, Dictionary<string, object> values) =>
        OldSchemaRows.InsertAsync(db, Kind, table, values, Ct);

    public void Dispose() => Database.Dispose();
}
