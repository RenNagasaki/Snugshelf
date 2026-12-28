using System.Data.Common;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Paths;
using Snugshelf.Data;
using Snugshelf.Data.Integrations;
using Snugshelf.Data.Sqlite;
using Snugshelf.Integrations.Arr;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Migrations;

/// <summary>
/// Migration <c>NeutralCoreTables</c> (work package criterion 2) on both providers: every *arr and YouTube row moves to the
/// neutral tables with its id, settings JSON whose parsed value equals the typed record, catalogue id rows from the TMDB
/// and TVDB ids, keys as decimal text and the request's target and service kept; <c>Down</c> restores the old rows
/// exactly and refuses, before any change, every row the old schema cannot hold. On SQLite the hand-built
/// <c>MediaRequest</c> table equals the one a fresh database gets from the model.
/// </summary>
public sealed class NeutralCoreTablesMigrationTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset T0 = NeutralCoreTablesHarness.T0;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] NewTables =
    [
        "ExternalService", "ExternalServiceTarget", "ExternalHolding", "ExternalHoldingCatalogueId", "ExternalPendingAction", "FeedSource",
        "FeedFollow", "FeedEntry", "FeedEntryState",
    ];

    private static void AssertJson(string expected, string? actual)
    {
        Assert.NotNull(actual);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(actual)), $"expected {expected}, stored {actual}");
    }

    private static async Task<Dictionary<string, List<string>>> OldRowsAsync(SnugshelfDbContext db)
    {
        var rows = new Dictionary<string, List<string>>();
        foreach (var table in NeutralCoreTablesHarness.OldTables)
            rows[table] = await NeutralCoreTablesHarness.RowsAsync(db, table);
        return rows;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Up_carries_every_row_over_with_its_id_and_Down_restores_the_old_rows_exactly(DatabaseKind kind)
    {
        using var harness = await NeutralCoreTablesHarness.SeedAsync(kind, postgres);
        var contexts = harness.Database.CreateContexts();
        Dictionary<string, List<string>> before;
        await using (var db = contexts.CreateDbContext())
            before = await OldRowsAsync(db);
        Assert.Equal([2, 3, 3, 4, 2, 2], NeutralCoreTablesHarness.OldTables.Select(t => before[t].Count));

        await harness.MigrateAsync();

        await using (var check = contexts.CreateDbContext())
        {
            var services = await check.ExternalServices.AsNoTracking().ToDictionaryAsync(s => s.Id, Ct);
            Assert.Equal(new[] { harness.RadarrId, harness.SonarrId }.Order(), services.Keys.Order());
            var (sonarr, radarr) = (services[harness.SonarrId], services[harness.RadarrId]);
            Assert.Equal(
                (ArrAddon.AddonId, "sonarr", "Sonarr", "http://sonarr.test/base", harness.ApiKeyEncrypted, ServiceWebhookSecrets.Hash(NeutralCoreTablesHarness.WebhookSecret), T0, 3L),
                (sonarr.AddonId, sonarr.Kind, sonarr.Name, sonarr.BaseUrl, sonarr.SecretEncrypted, sonarr.WebhookSecretHash, sonarr.CreatedAt, sonarr.Version));
            Assert.Equal(
                ("snugshelf.arr", "radarr", "Radarr", "http://radarr.test", harness.ApiKeyEncrypted, (string?)null, T0, 1L),
                (radarr.AddonId, radarr.Kind, radarr.Name, radarr.BaseUrl, radarr.SecretEncrypted, radarr.WebhookSecretHash, radarr.CreatedAt, radarr.Version));
            AssertJson(harness.SonarrSettings.Write(), sonarr.Settings);
            AssertJson(harness.RadarrSettings.Write(), radarr.Settings);
            var sonarrSettings = ArrServiceSettings.Parse(sonarr.Settings)!;
            Assert.Equal(harness.SonarrMappings, sonarrSettings.PathMappings);
            Assert.Equal("/media/Kinderfilme & Maerchen", sonarrSettings.PathMappings[1].From);
            Assert.Equal("/srv/Animé", sonarrSettings.PathMappings[2].To);
            Assert.True(sonarrSettings.RemoveEntryAfterDelete);
            var radarrSettings = ArrServiceSettings.Parse(radarr.Settings)!;
            Assert.Equal(harness.RadarrMappings, radarrSettings.PathMappings);
            Assert.False(radarrSettings.RemoveEntryAfterDelete);

            var targets = await check.ExternalServiceTargets.AsNoTracking().ToDictionaryAsync(t => t.Id, Ct);
            var expectedTargets = new[]
            {
                (Id: harness.SonarrStandardTargetId, Service: harness.SonarrId, Content: "series", Name: "Sonarr HD", Quality: "standard", Version: 2L, Settings: NeutralCoreTablesHarness.SonarrStandardSettings),
                (Id: harness.Sonarr4KTargetId, Service: harness.SonarrId, Content: "series", Name: "Sonarr 4K", Quality: "uhd", Version: 1L, Settings: NeutralCoreTablesHarness.Sonarr4KSettings),
                (Id: harness.RadarrTargetId, Service: harness.RadarrId, Content: "movie", Name: "Radarr HD", Quality: ExternalQuality.Standard, Version: 5L, Settings: NeutralCoreTablesHarness.RadarrTargetSettings),
            };
            Assert.Equal(expectedTargets.Select(t => t.Id).Order(), targets.Keys.Order());
            foreach (var expected in expectedTargets)
            {
                var target = targets[expected.Id];
                Assert.Equal((expected.Service, expected.Content, expected.Name, expected.Quality, true, T0, expected.Version),
                    (target.ServiceId, target.ContentKind, target.Name, target.Quality, target.IsDefault, target.CreatedAt, target.Version));
                AssertJson(expected.Settings.Write(), target.Settings);
                var parsed = ArrTargetSettings.Parse(target.Settings)!;
                Assert.Equal(expected.Settings.Write(), parsed.Write());
                Assert.Equal(expected.Settings.Tags, parsed.Tags);
                Assert.Equal(expected.Settings.AnimeTags, parsed.AnimeTags);
                Assert.Equal((expected.Settings.MinimumAvailability, expected.Settings.SeriesType, expected.Settings.SeasonFolders, expected.Settings.AnimeQualityProfileId),
                    (parsed.MinimumAvailability, parsed.SeriesType, parsed.SeasonFolders, parsed.AnimeQualityProfileId));
            }
            Assert.Equal("inCinemas", JsonNode.Parse(targets[harness.RadarrTargetId].Settings)!["minimumAvailability"]!.GetValue<string>());
            Assert.Null(JsonNode.Parse(targets[harness.RadarrTargetId].Settings)!.AsObject()["seasonFolders"]);

            var holdings = await check.ExternalHoldings.AsNoTracking().ToDictionaryAsync(h => h.Id, Ct);
            Assert.Equal(
                [
                    (harness.MovieHoldingId, harness.RadarrId, "42", "movie", "6", (string?)null),
                    (harness.ShowHoldingId, harness.SonarrId, "7", "series", "4", "1,2"),
                    (harness.TvdbOnlyHoldingId, harness.SonarrId, "8", "series", "7", "1"),
                ],
                new[] { harness.MovieHoldingId, harness.ShowHoldingId, harness.TvdbOnlyHoldingId }
                    .Select(id => holdings[id])
                    .Select(h => (h.Id, h.ServiceId, h.ExternalEntryKey, h.ContentKind, h.QualityKey, h.HeldSeasons is { } seasons ? string.Join(",", seasons) : null)));
            Assert.All(holdings.Values, h => Assert.Equal(harness.HoldingsSyncedAt, h.SyncedAt));
            Assert.Equal(3, holdings.Count);
            var ids = await check.ExternalHoldingCatalogueIds.AsNoTracking().ToListAsync(Ct);
            Assert.Equal(
                new[]
                {
                    (harness.MovieHoldingId, "tmdb", "603"), (harness.ShowHoldingId, "tmdb", "1399"), (harness.ShowHoldingId, "tvdb", "121361"),
                    (harness.TvdbOnlyHoldingId, "tvdb", "999"),
                }.Order(),
                ids.Select(i => (i.HoldingId, i.Provider, i.Key)).Order());

            var pending = await check.ExternalPendingActions.AsNoTracking().ToDictionaryAsync(p => p.Id, Ct);
            var expectedPending = new[]
            {
                (Id: harness.MoviePendingId, Service: harness.RadarrId, Kind: "unmonitor-movie", Ids: NeutralCoreTablesHarness.MovieUnmonitor, Library: (Guid?)harness.MoviesLibraryId, Attempts: 0, Error: (string?)null),
                (Id: harness.EpisodePendingId, Service: harness.SonarrId, Kind: "unmonitor-episode", Ids: NeutralCoreTablesHarness.EpisodeUnmonitor, Library: (Guid?)harness.ShowsLibraryId, Attempts: 2, Error: (string?)"timeout"),
                (Id: harness.SeasonPendingId, Service: harness.SonarrId, Kind: "unmonitor-season", Ids: NeutralCoreTablesHarness.SeasonUnmonitor, Library: (Guid?)harness.ShowsLibraryId, Attempts: 0, Error: (string?)null),
                (Id: harness.SeriesPendingId, Service: harness.SonarrId, Kind: "unmonitor-series", Ids: NeutralCoreTablesHarness.SeriesUnmonitor, Library: (Guid?)null, Attempts: 1, Error: (string?)null),
            };
            Assert.Equal(expectedPending.Select(p => p.Id).Order(), pending.Keys.Order());
            foreach (var expected in expectedPending)
            {
                var action = pending[expected.Id];
                Assert.Equal((expected.Service, expected.Kind, expected.Library, (Guid?)null, T0, expected.Attempts, expected.Error),
                    (action.ServiceId, action.ActionKind, action.LibraryId, action.CandidateId, action.CreatedAt, action.Attempts, action.LastError));
                AssertJson(expected.Ids.Write(), action.Payload);
                Assert.Equal(expected.Ids.Write(), ArrUnmonitorIds.Parse(action.Payload)!.Write());
            }

            var requests = await check.MediaRequests.AsNoTracking().ToDictionaryAsync(r => r.Id, Ct);
            var withOverrides = requests[harness.OverridesRequestId];
            Assert.Equal((harness.RadarrTargetId, (Guid?)harness.RadarrId, "42", MediaRequestStatus.Sent, 2L, "603"),
                (withOverrides.TargetId, withOverrides.ServiceId, withOverrides.ExternalEntryKey, withOverrides.Status, withOverrides.Version, withOverrides.CatalogueKey));
            AssertJson(NeutralCoreTablesHarness.Overrides.Write(), withOverrides.TargetSettings);
            var overrides = ArrRequestOverrides.Parse(withOverrides.TargetSettings)!;
            Assert.Equal((9, "/movies4k"), (overrides.QualityProfileId, overrides.RootFolderPath));
            Assert.Equal([3], overrides.Tags!);
            var plain = requests[harness.PlainRequestId];
            Assert.Equal((harness.SonarrStandardTargetId, (Guid?)null, (string?)null, (string?)null, "121361"),
                (plain.TargetId, plain.ServiceId, plain.ExternalEntryKey, plain.TargetSettings, plain.AlternateIds?.GetValueOrDefault(TransitionalCatalogue.TvdbProviderId)));

            var states = await check.FeedEntryStates.AsNoTracking().OrderBy(s => s.ExternalId).ToListAsync(Ct);
            Assert.Equal(
                [
                    (harness.PositionStateId, harness.UserId, TransitionalFeeds.YouTubeSourceKind, "AAAAAAAAAA1", (DateTimeOffset?)null, (int?)30, T0.AddHours(1)),
                    (harness.WatchedStateId, harness.UserId, "snugshelf.youtube", "dQw4w9WgXcQ", (DateTimeOffset?)T0, (int?)212, T0),
                ],
                states.Select(s => (s.Id, s.UserId, s.SourceKind, s.ExternalId, s.WatchedAt, s.PositionSeconds, s.UpdatedAt)));
            Assert.Equal((0, 0, 0), (await check.FeedSources.CountAsync(Ct), await check.FeedFollows.CountAsync(Ct), await check.FeedEntries.CountAsync(Ct)));

            foreach (var dropped in new[] { "ArrInstance", "ArrRequestTarget", "ArrLibraryEntry", "ArrUnmonitorPending", "YouTubeVideoState" })
                Assert.Empty(await OldSchemaRows.ColumnsAsync(check, kind, dropped, Ct));
            Assert.Empty((await OldSchemaRows.ColumnsAsync(check, kind, "MediaRequest", Ct))
                .Intersect(["ArrInstanceId", "ArrEntryId", "QualityProfileId", "RootFolderPath", "Tags"]));

            await harness.RollBackAsync();
        }

        await using var old = contexts.CreateDbContext();
        var after = await OldRowsAsync(old);
        foreach (var table in NeutralCoreTablesHarness.OldTables)
            Assert.Equal(before[table], after[table]);
        foreach (var table in NewTables)
            Assert.Empty(await OldSchemaRows.ColumnsAsync(old, kind, table, Ct));
        Assert.Empty((await OldSchemaRows.ColumnsAsync(old, kind, "MediaRequest", Ct)).Intersect(["ServiceId", "ExternalEntryKey", "TargetSettings"]));
    }

    [Fact]
    public async Task On_sqlite_the_rebuilt_MediaRequest_table_equals_the_one_of_a_fresh_database()
    {
        using var harness = await NeutralCoreTablesHarness.MigratedAsync(DatabaseKind.Sqlite, postgres);
        var freshPath = Path.Combine(harness.Database.Root, "fresh.db");
        var fresh = new SnugshelfDbContextFactory(new SqliteProvider(freshPath));
        await using (var db = fresh.CreateDbContext())
            Assert.True(await db.Database.EnsureCreatedAsync(Ct));

        await using var migrated = harness.Database.CreateContexts().CreateDbContext();
        await using var created = fresh.CreateDbContext();
        Assert.Equal(await SqliteSchemaAsync(created, "MediaRequest"), await SqliteSchemaAsync(migrated, "MediaRequest"));
        var rows = await migrated.MediaRequests.AsNoTracking().OrderBy(r => r.Title).Select(r => new { r.TargetId, r.ServiceId }).ToListAsync(Ct);
        Assert.Equal([(harness.RadarrTargetId, (Guid?)harness.RadarrId), (harness.SonarrStandardTargetId, null)], rows.Select(r => (r.TargetId!.Value, r.ServiceId)));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    private static async Task<List<string>> SqliteSchemaAsync(SnugshelfDbContext db, string table)
    {
        var columns = await db.Database.SqlQueryRaw<string>(
            """SELECT 'column ' || "name" || ' ' || "type" || ' notnull=' || "notnull" || ' default=' || COALESCE("dflt_value", '-') || ' pk=' || "pk" AS "Value" FROM pragma_table_info({0}) ORDER BY "name" """,
            table).ToListAsync(Ct);
        var keys = await db.Database.SqlQueryRaw<string>(
            """SELECT 'fk ' || "from" || ' -> ' || "table" || '.' || "to" || ' delete=' || "on_delete" || ' update=' || "on_update" AS "Value" FROM pragma_foreign_key_list({0}) ORDER BY "from" """,
            table).ToListAsync(Ct);
        var indexes = await db.Database.SqlQueryRaw<string>(
            """SELECT 'index ' || "name" || ' ' || COALESCE("sql", '-') AS "Value" FROM sqlite_master WHERE "type" = 'index' AND "tbl_name" = {0} ORDER BY "name" """,
            table).ToListAsync(Ct);
        Assert.NotEmpty(keys);
        return [.. columns, .. keys, .. indexes];
    }

    public static TheoryData<DatabaseKind, string> GuardBranches
    {
        get
        {
            var data = new TheoryData<DatabaseKind, string>();
            foreach (var kind in new[] { DatabaseKind.Sqlite, DatabaseKind.Postgres })
            {
                foreach (var branch in Branches)
                    data.Add(kind, branch);
            }
            return data;
        }
    }

    private static readonly string[] Branches =
    [
        "service-addon", "service-kind", "service-mappings-length", "service-unknown-key",
        "target-content-kind", "target-quality", "target-no-profile", "target-no-root-folder", "target-root-folder-length", "target-tags-length",
        "target-unknown-value", "target-unknown-key",
        "request-root-folder-length", "request-unknown-key", "request-entry-key",
        "holding-content-kind", "holding-entry-key", "holding-quality-key", "holding-provider",
        "pending-kind", "state-source-kind", "state-external-id-length", "feed-source", "feed-follow", "feed-entry",
    ];

    [Theory]
    [MemberData(nameof(GuardBranches))]
    public async Task Down_refuses_a_row_the_old_schema_cannot_hold_and_changes_nothing(DatabaseKind kind, string branch)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        await using (var db = contexts.CreateDbContext())
        {
            AddRowsOf(db, branch);
            await db.SaveChangesAsync(Ct);
        }
        var counts = await CountsAsync(contexts);
        Assert.True(counts.Values.Sum() > 0);

        await using (var db = contexts.CreateDbContext())
        {
            var error = await Assert.ThrowsAnyAsync<DbException>(async () =>
                await db.GetService<IMigrator>().MigrateAsync(NeutralCoreTablesHarness.MigrationBefore(db, NeutralCoreTablesHarness.Migration), cancellationToken: Ct));
            Assert.Contains(kind == DatabaseKind.Sqlite ? "NeutralCoreTablesDownGuard" : "NeutralCoreTables cannot be reverted", error.Message, StringComparison.Ordinal);
        }

        await using var check = contexts.CreateDbContext();
        Assert.EndsWith(NeutralCoreTablesHarness.Migration, (await check.Database.GetAppliedMigrationsAsync(Ct)).Last(), StringComparison.Ordinal);
        Assert.Equal(counts, await CountsAsync(contexts));
    }

    private static async Task<Dictionary<string, int>> CountsAsync(SnugshelfDbContextFactory contexts)
    {
        await using var db = contexts.CreateDbContext();
        var counts = new Dictionary<string, int>();
        foreach (var table in NewTables.Append("MediaRequest"))
        {
            var sql = $"""SELECT COUNT(*) AS "Value" FROM "{table}" """;
            counts[table] = (await db.Database.SqlQueryRaw<int>(sql).ToListAsync(Ct)).Single();
        }
        return counts;
    }

    private static void AddRowsOf(SnugshelfDbContext db, string branch)
    {
        var user = new User { Name = "Anna", NameKey = "ANNA", CreatedAt = T0 };
        var library = new Library { Name = "Shows", Type = VideoTypeNames.Shows, CreatedAt = T0 };
        db.AddRange(user, library);
        var service = ArrRows.Service(ArrKind.Sonarr, "Sonarr", "http://sonarr.test", T0);
        service.Settings = new ArrServiceSettings().Write();
        db.ExternalServices.Add(service);
        var target = ArrRows.Target(service.Id, ArrKind.Sonarr, "Sonarr HD", 4, "/tv", T0);
        var holding = ArrRows.Holding(service.Id, 7, DiscoverKind.Show, "1399", "121361", 4, [1], T0);
        var request = new MediaRequest
        {
            UserId = user.Id, Kind = DiscoverKind.Show, Title = "Thrones", CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = "1399",
            TargetId = target.Id, ServiceId = service.Id, CreatedAt = T0,
        };
        var source = new FeedSource { AddonId = "x.y", ExternalId = "channel", Title = "Channel" };
        var longPath = "/" + new string('p', ArrTargetSettings.MaxRootFolderLength);
        var manyTags = Enumerable.Range(1000, 1000).ToList();
        switch (branch)
        {
            case "service-addon":
                service.AddonId = "x.y";
                break;
            case "service-kind":
                service.Kind = "lidarr";
                break;
            case "service-mappings-length":
                service.Settings = new ArrServiceSettings
                {
                    PathMappings = [.. Enumerable.Range(0, 60).Select(i => new PathMapping($"/media/{i:D3}/" + new string('a', 60), $"/srv/{i:D3}/" + new string('b', 60)))],
                }.Write();
                Assert.InRange(service.Settings.Length, 8100, ExternalService.MaxSettingsLength);
                break;
            case "service-unknown-key":
                service.Settings = """{"pathMappings":[],"removeEntryAfterDelete":false,"extra":1}""";
                break;
            case "target-content-kind":
                target.ContentKind = "clip";
                break;
            case "target-quality":
                target.Quality = "hdr";
                break;
            case "target-no-profile":
                target.Settings = """{"rootFolderPath":"/tv","tags":[]}""";
                break;
            case "target-no-root-folder":
                target.Settings = """{"qualityProfileId":4,"tags":[]}""";
                break;
            case "target-root-folder-length":
                target.Settings = new ArrTargetSettings { QualityProfileId = 4, RootFolderPath = longPath }.Write();
                break;
            case "target-tags-length":
                target.Settings = new ArrTargetSettings { QualityProfileId = 4, RootFolderPath = "/tv", Tags = manyTags }.Write();
                break;
            case "target-unknown-value":
                target.Settings = """{"qualityProfileId":4,"rootFolderPath":"/tv","seriesType":"weekly"}""";
                break;
            case "target-unknown-key":
                target.Settings = """{"qualityProfileId":4,"rootFolderPath":"/tv","languageProfileId":1}""";
                break;
            case "request-root-folder-length":
                request.TargetSettings = new ArrRequestOverrides { RootFolderPath = longPath }.Write();
                break;
            case "request-unknown-key":
                request.TargetSettings = """{"qualityProfileId":9,"x":1}""";
                break;
            case "request-entry-key":
                request.ExternalEntryKey = "tt0133093";
                break;
            case "holding-content-kind":
                holding.Holding.ContentKind = "clip";
                break;
            case "holding-entry-key":
                holding.Holding.ExternalEntryKey = "abc";
                break;
            case "holding-quality-key":
                holding.Holding.QualityKey = "99999999999";
                break;
            case "holding-provider":
                holding.Ids[0].Provider = "imdb";
                break;
            case "pending-kind":
                db.ExternalPendingActions.Add(new ExternalPendingAction { ServiceId = service.Id, ActionKind = "refresh", CreatedAt = T0 });
                break;
            case "state-source-kind":
                db.FeedEntryStates.Add(new FeedEntryState { UserId = user.Id, SourceKind = "x.y", ExternalId = "a", UpdatedAt = T0 });
                break;
            case "state-external-id-length":
                db.FeedEntryStates.Add(new FeedEntryState { UserId = user.Id, SourceKind = TransitionalFeeds.YouTubeSourceKind, ExternalId = new string('v', 33), UpdatedAt = T0 });
                break;
            case "feed-source":
                db.FeedSources.Add(source);
                break;
            case "feed-follow":
                db.FeedSources.Add(source);
                db.FeedFollows.Add(new FeedFollow { UserId = user.Id, LibraryId = library.Id, FeedSourceId = source.Id, CreatedAt = T0 });
                break;
            case "feed-entry":
                db.FeedSources.Add(source);
                db.FeedEntries.Add(new FeedEntry { FeedSourceId = source.Id, ExternalId = "v1", Title = "Video", PublishedAt = T0, FetchedAt = T0 });
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(branch), branch, null);
        }
        db.ExternalServiceTargets.Add(target);
        holding.AddTo(db);
        db.MediaRequests.Add(request);
    }
}
