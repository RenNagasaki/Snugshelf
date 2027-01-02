using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.Tests.Shared.Plex;

namespace Snugshelf.IntegrationTests.Addons.PlexUpgrade;

/// <summary>
/// What the image with the built-in Plex code left in its database after one import of the library and history of
/// <see cref="PlexScenario"/>: the source with schedule, mappings, records and events, an archived source of an older
/// server, an imported playlist and wish, a run whose report and two self-imports whose jobs hold <c>plex.*</c> codes, a
/// queued run and a queued self-import, and the client identifier. There is no <c>AddonState</c> row of <c>snugshelf.plex</c>.
/// </summary>
/// <remarks>
/// Hashes, keys, JSON, codes and the purpose of the protector are literals of the stored format, recorded from an import by
/// the built-in code on the same library, and must not follow renamed constants.
/// </remarks>
internal static class OldPlexData
{
    public const string ClientIdentifier = "snugshelf-0123456789abcdef0123456789abcdef";
    public const string PlaylistKey = "plex:8a65ef3e7f42e27a47b33e5aeb894562a5e40640:900";
    public const string Schedule = "30 4 * * *";

    private const string ArchivedMachine = "00000000000000000000000000000000000000aa";

    public static readonly DateTimeOffset SeededAt = new(2026, 12, 29, 18, 0, 0, TimeSpan.Zero);

    public static readonly Guid Owner = Id(1);
    public static readonly Guid Home = Id(2);
    public static readonly Guid Movies = Id(3);
    public static readonly Guid Shows = Id(4);
    public static readonly Guid Source = Id(5);
    public static readonly Guid Archived = Id(6);
    public static readonly Guid ImportedRun = Id(7);
    public static readonly Guid Playlist = Id(8);
    public static readonly Guid QueuedRun = Id(9);
    public static readonly Guid QueuedSelfImport = Id(10);
    public static readonly Guid ExpiredSelfImport = Id(11);
    public static readonly Guid LimitedSelfImport = Id(12);

    private static readonly DateTimeOffset ImportedAt = SeededAt.AddDays(-1);

    /// <summary>
    /// Every source item with a state or a play: library 1 holds the films, library 2 the episodes. A hash of the state
    /// means the item has a match in the library here, without one it is unmatched and its plays are parked.
    /// </summary>
    private static readonly OldSourceItem[] SourceItems =
    [
        new("304", null, "add13bd5eefe7a47ea46a358d467af6262552fe995524af75f39bbc0f33aefdb", Home, true, 1730929361, 4, 0, 90,
            "bb78de64934e1ea7a49da5394dfa6d0be70445d04e69cead0341e5cda9d41aeb", 0,
            ["19832:1730724933", "19861:1730754295", "19937:1730844405", "19988:1730929361"]),
        new("315", null, "3b167ba89fc11c64df7cc50540a158af1b5ff882431a28878b3f6dee698d91e4", Home, true, 1730852192, 1, 0, null, null, 0,
            ["19938:1730852192"]),
        new("885", null, "eca420ab6dbcc041fe758400ccebc957b07cac648b0cde9331a11acd27d2766d", Owner, true, 1732013899, 3, 0, null,
            "8e1710e496110497a60e79797cceeeb182da65290d0597c500dba71a9c18db36", 2, ["21905:1732013899"]),
        new("46730", null, "7316e579fab68e841dfcf9250963faedb40b1e0872b68994bde39a299c19381a", Home, false, 1730207275, 0, 0, null,
            "03ff49ce910fc6a923d0b9530429a4e3dba2d7a4fed7a24159f3337e1393ed89", 0, ["19414:1730147361", "19470:1730207275"]),
        new("76197", null, "4b93b7ed52fbd1b1f121fe9452ceb569b9ff67744e6979697d0fa826ea5be353", Owner, true, 1731830005, 2, 0, 80,
            "8ce413a65917314b7d8a00de8a2ef177f6dd390e932f9143ef1653e612ce9db8", 0, ["20482:1731829973", "20485:1731830005"]),
        new("9509", (7, 1), "86796e1fe81f87ac1383107bb1605c7d45193542e569cf12e3f9e99469eedad9", Owner, false, 1728145207, 0, 6_000_000_000, null,
            "acb18962b8eb7cbc531be98f8458fa2d88e88ae582aaf0777bb870518ee64264", 0, ["17868:1728145207"]),
        new("9510", (7, 2), "a62ac2eeed55300ebd51e87ecdc1fb3e602e512c845bd501bc4b5c8157156f11", Owner, false, 1731859715, 0, 0, null,
            "73172b0f959f8f473a60f2305508bd5cba6171c65c9b60f170ca2e37997d201e", 0, ["20489:1731859715"]),
        new("9511", (7, 3), "b90495fc8d06077e0ab6ec5c1845023febe155f00d58df06aed5f6a489abcbd2", Owner, false, 1731943834, 0, 0, null, null, 0,
            ["20590:1731943834"]),
        new("9512", (7, 4), "045920bb083a408637de3777667ae8235abd9806d1fc9469d00e12c6dd4123a2", Owner, false, 1733087066, 0, 0, null, null, 0,
            ["22520:1733087066"]),
        new("9513", (7, 5), "31c6f6c5ec5f640c1473426f152075fbd61ea8c7f014e3364be37a86d655497e", Owner, false, 1733095533, 0, 0, null, null, 0,
            ["22523:1733095533"]),
        new("12465", (1, 1), "e120af429020a2e20eff388b30cc24004334a6e4588e0e398871b4444994091b", Home, false, 1730674696, 0, 0, null, null, 0,
            ["19794:1730674696"]),
        new("12466", (1, 2), "3e79fd49a26461022e803e5044625388dedb90dfec290653d67692b4aa2f2a4e", Home, false, 1730677292, 0, 0, null, null, 0,
            ["19795:1730677292"]),
        new("12467", (1, 3), "145b6ec72ebc290549e2ec8c6f494637e352b2948f64b1c98395326a73b66f62", Home, false, 1730679810, 0, 0, null, null, 0,
            ["19796:1730679810"]),
        new("12468", (1, 4), "3a494872a7d79ab342381210961d7c8140ef2a2b084c7812a62a2da5ce65da9e", Home, false, 1730682307, 0, 0, null, null, 0,
            ["19797:1730682307"]),
        new("12469", (1, 5), "926a2d89a3ff308ee1b3b8db41bf26ffa25b008e595dd0564f3668b536001b78", Home, false, 1730684726, 0, 0, null, null, 0,
            ["19798:1730684726"]),
        new("15338", (13, 8), "f055d6bc302ff3991960c268e904a60dd5c32e9bd6ff4f58005bda56447474c8", Owner, true, 1728135229, 1, 0, null,
            "7bfaa56ef84e37f5d1d130148672310284174c77fb7ef732722c82a42aa0a9e5", 0, ["17859:1728135229"]),
        new("80178", (2, 1), "3020cbb1c674ac7744523ab9b6060862be146b118a02c3dd12a348c24affef67", Owner, false, 1730009473, 0, 0, null, null, 0,
            ["19281:1730009473"]),
        new("80179", (2, 2), "622e3801c0bfbf7685093e03e97e0bac624c1f3d2049d22e218eee40ee5dc640", Owner, false, 1730011316, 0, 0, null, null, 0,
            ["19284:1730011316"]),
        new("80390", (2, 3), "19c759f53fcce70f878d00d631f11d7c5447c0deadd06c29fb74428d8bca7d96", Owner, false, 1730013408, 0, 0, null, null, 0,
            ["19286:1730013408"]),
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>One account's state of one Plex item; its times are Unix seconds and its plays <c>historyId:viewedAt</c>.</summary>
    private sealed record OldSourceItem(string RatingKey, (int Season, int Number)? Episode, string IdentityHash, Guid User, bool Watched, long LastPlayedAt,
        int PlayCount, long PositionTicks, int? Rating, string? StateHash, int Offset, string[] Plays)
    {
        public string Library => Episode is null ? "1" : "2";

        public string SourceKey => $"{Library}:plex://synthetic/{RatingKey}";

        public string CatalogueId => (5_000_000 + int.Parse(RatingKey, CultureInfo.InvariantCulture)).ToString(CultureInfo.InvariantCulture);

        public DateTimeOffset LastPlayed => DateTimeOffset.FromUnixTimeSeconds(LastPlayedAt);

        public string ExternalIds => Episode is { } e
            ? $$$"""{"ids":{"tmdb":"{{{CatalogueId}}}"},"episode":{"ShowExternalIds":{"tvdb":"2000"},"Season":{{{e.Season}}},"Episode":{{{e.Number}}},"Numbering":"file","Ordering":"tvdb.aired"}}"""
            : $$$"""{"ids":{"tmdb":"{{{CatalogueId}}}"},"episode":null}""";

        public string State
        {
            get
            {
                var at = $"\"{LastPlayed.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture)}\"";
                var rating = Rating?.ToString(CultureInfo.InvariantCulture) ?? "null";
                return $$"""{"watched":{{(Watched ? "true" : "false")}},"watchedAt":{{(Watched ? at : "null")}},"lastPlayedAt":{{at}},"playCount":{{PlayCount}},"positionTicks":{{PositionTicks}},"rating":{{rating}}}""";
            }
        }
    }

    /// <summary>The library item of <paramref name="ratingKey"/>.</summary>
    public static Guid ItemOf(string ratingKey) => Id(1_000_000 + int.Parse(ratingKey, CultureInfo.InvariantCulture));

    /// <summary>Written on a running host, whose key ring protects the connection.</summary>
    public static async Task SeedAsync(ItemHost old)
    {
        var root = old.Db.Root;
        var (moviesFolder, showsFolder) = (Path.Combine(root, "media", "movies"), Path.Combine(root, "media", "tv"));
        await using var db = await old.ContextAsync();
        var libraries = new[] { Library(Movies, "Filme", "movies", moviesFolder), Library(Shows, "Serien", "shows", showsFolder) };
        db.AddRange(Person(Owner, "owner"), Person(Home, "home"));
        db.AddRange(libraries.AsEnumerable<object>());
        db.UserLibraryAccess.AddRange(libraries.SelectMany(l => new[] { Owner, Home }.Select(u => new UserLibraryAccess { UserId = u, LibraryId = l.Id })));
        AddItems(db, libraries[0], libraries[1]);

        var protector = old.Host.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("Snugshelf.Import.ImportSource.Config");
        var mappings = $$"""[{"from":"/data/movies","to":{{JsonSerializer.Serialize(moviesFolder)}}},{"from":"/data/tv","to":{{JsonSerializer.Serialize(showsFolder)}}}]""";
        db.ImportSources.AddRange(
            new ImportSource
            {
                Id = Source, Type = "plex", Name = "Plex", SourceInstanceKey = PlexScenario.MachineIdentifier,
                ConfigEncrypted = protector.Protect($$"""{"Url":"http://plex.test:32400/","Token":"{{PlexScenario.OwnerToken}}"}"""), PathMappings = mappings,
                Platform = SourcePlatform.Posix, Schedule = Schedule, ParallelMode = true, MaxImportAgeHours = 12, LastRunAt = ImportedAt, LastSuccessAt = ImportedAt,
                CreatedAt = SeededAt.AddDays(-30),
            },
            new ImportSource
            {
                Id = Archived, Type = "plex", Name = "Old Plex", SourceInstanceKey = ArchivedMachine, PathMappings = mappings, Platform = SourcePlatform.Posix,
                LastRunAt = SeededAt.AddDays(-35), LastSuccessAt = SeededAt.AddDays(-35), ArchivedAt = SeededAt.AddDays(-31), CreatedAt = SeededAt.AddDays(-50),
            });
        db.ImportSourceLibraries.AddRange(MappedLibrary(Source, "1", Movies), MappedLibrary(Source, "2", Shows), MappedLibrary(Archived, "1", Movies));
        db.ImportAccountMaps.AddRange(MappedAccount(Source, "1", Owner), MappedAccount(Source, "1001", Home), MappedAccount(Source, "1002", null),
            MappedAccount(Archived, "1", Owner));
        foreach (var item in SourceItems)
            AddSourceItem(db, item);
        AddArchivedHistory(db);
        AddJobs(db);

        db.Playlists.Add(new Playlist
        {
            Id = Playlist, UserId = Owner, Name = "Abendprogramm", ImportKey = PlaylistKey, CreatedAt = ImportedAt, UpdatedAt = ImportedAt,
        });
        db.PlaylistEntries.AddRange(new[] { "885", "304" }.Select((k, i) =>
            new PlaylistEntry { PlaylistId = Playlist, ItemId = ItemOf(k), Position = i, AddedAt = ImportedAt }));
        db.WatchlistWishes.Add(new WatchlistWish
        {
            UserId = Owner, CatalogueProvider = "tmdb", CatalogueKey = "5502", Kind = DiscoverKind.Movie, Title = "Fernweh", Year = 2024, AddedAt = ImportedAt,
        });
        await db.SaveChangesAsync(Ct);
        Assert.Equal(1, await db.ServerSettings.ExecuteUpdateAsync(u => u.SetProperty(s => s.PlexClientIdentifier, ClientIdentifier), Ct));
    }

    private static Guid Id(int number) => new($"01a2c000-0000-7000-8000-{number:d12}");

    private static User Person(Guid id, string name) => new() { Id = id, Name = name, NameKey = User.NormalizeName(name), Role = UserRole.User, CreatedAt = SeededAt.AddDays(-60) };

    private static Library Library(Guid id, string name, string type, string folder)
    {
        var library = new Library { Id = id, Name = name, Type = type, Settings = "{}", CreatedAt = SeededAt.AddDays(-60), HistoryBaselineAt = ImportedAt };
        library.Folders.Add(new LibraryFolder { Path = folder, InitialScanCompletedAt = SeededAt.AddDays(-60) });
        return library;
    }

    private static ImportSourceLibrary MappedLibrary(Guid source, string key, Guid library) => new() { ImportSourceId = source, SourceLibraryKey = key, LibraryId = library };

    private static ImportAccountMap MappedAccount(Guid source, string account, Guid? user) => new() { ImportSourceId = source, SourceAccountKey = account, UserId = user };

    private static void AddItems(SnugshelfDbContext db, Library movies, Library shows)
    {
        var show = Item(Id(100), shows, "show", "Show", null, null, null);
        db.Add(show);
        var seasons = SourceItems.Where(s => s.StateHash is not null).Select(s => s.Episode?.Season).OfType<int>().Distinct()
            .ToDictionary(n => n, n => Item(Id(100 + n), shows, "season", "Season " + n, show, null, n));
        db.AddRange(seasons.Values.AsEnumerable<object>());
        foreach (var source in SourceItems.Where(s => s.StateHash is not null))
        {
            var (library, folder) = source.Episode is null ? (movies, "S1") : (shows, "S2");
            var item = source.Episode is { } e
                ? Item(ItemOf(source.RatingKey), shows, "episode", "Episode " + source.RatingKey, seasons[e.Season], e.Season, e.Number)
                : Item(ItemOf(source.RatingKey), movies, "movie", "Movie " + source.RatingKey, null, null, null);
            (item.AddedAt, item.AddedAtSource) = (DateTimeOffset.FromUnixTimeSeconds(1_650_000_000), AddedAtSource.Import);
            var version = new MediaVersion { ItemId = item.Id, Container = "mkv", Width = 1920, Height = 1080, Runtime = TimeSpan.FromMinutes(90) };
            var file = new MediaFile
            {
                MediaVersionId = version.Id, LibraryFolderId = library.Folders[0].Id, Path = Path.Combine(library.Folders[0].Path, folder, source.RatingKey + ".mkv"),
                Size = 1000, MTime = SeededAt.AddDays(-60), ChaptersProbedAt = SeededAt.AddDays(-60),
            };
            db.AddRange(item, version, file, new MediaStream
            {
                MediaFileId = file.Id, Index = 0, Type = MediaStreamType.Video, Codec = "h264", Profile = "High", Level = 41, BitDepth = 8, Width = 1920,
                Height = 1080, FrameRate = 24,
            });
        }
    }

    private static Item Item(Guid id, Library library, string kind, string title, Item? parent, int? season, int? number) => new()
    {
        Id = id, LibraryId = library.Id, ParentId = parent?.Id, Kind = ItemKind.FromStored(kind), Title = title, SortTitle = title, ParentIndexNumber = season,
        IndexNumber = number, AddedAt = SeededAt.AddDays(-60), AddedAtSource = AddedAtSource.Scan, CreatedAt = SeededAt.AddDays(-60), UpdatedAt = SeededAt.AddDays(-60),
    };

    private static void AddSourceItem(SnugshelfDbContext db, OldSourceItem old)
    {
        Guid? item = old.StateHash is null ? null : ItemOf(old.RatingKey);
        var row = new ImportSourceItem
        {
            ImportSourceId = Source, SourceItemKey = old.SourceKey, SourceLibraryKey = old.Library,
            Kind = old.Episode is null ? ImportItemKind.Movie : ImportItemKind.Episode, ItemId = item,
            Status = item is null ? ImportMatchStatus.Unmatched : ImportMatchStatus.Matched, MatchedBy = ImportMatchedBy.Auto, SourceExternalIds = old.ExternalIds,
            SourcePath = old.Episode is null ? $"/data/movies/S1/{old.RatingKey}.mkv" : $"/data/tv/S2/{old.RatingKey}.mkv",
            Title = (old.Episode is null ? "movie " : "episode ") + old.RatingKey, IdentityHash = old.IdentityHash,
        };
        db.AddRange(row, new ImportSourceItemKey { ImportSourceItemId = row.Id, Provider = "tmdb", Value = old.CatalogueId }, new ImportRecord
        {
            ImportSourceItemId = row.Id, UserId = old.User, Hash = old.StateHash, ImportedAt = ImportedAt, ImportedPlayOffset = old.Offset, LastPlayedAt = old.LastPlayed,
            SourceState = old.State,
        });
        if (old.Episode is { } e)
            db.Add(new ImportSourceItemKey { ImportSourceItemId = row.Id, Provider = "show-tvdb", Value = $"2000:{e.Season}:{e.Number}:file" });
        db.PlayEvents.AddRange(old.Plays.Select(p => Play(Source, old.User, item, p, old.SourceKey)));
        if (item is { } id)
        {
            db.UserItemStates.Add(new UserItemState
            {
                UserId = old.User, ItemId = id, Watched = old.Watched, WatchedChangedAt = old.Watched ? old.LastPlayed : null, PlayCount = old.Plays.Length + old.Offset,
                LastPlayedAt = old.LastPlayed, PositionTicks = old.PositionTicks, Rating = old.Rating,
            });
        }
    }

    private static PlayEvent Play(Guid source, Guid user, Guid? item, string play, string sourceItem) => new()
    {
        UserId = user, ItemId = item, PlayedAt = DateTimeOffset.FromUnixTimeSeconds(long.Parse(play.Split(':')[1], CultureInfo.InvariantCulture)),
        Origin = PlayOrigin.Import, ImportSourceId = source, SourceKey = play, SourceItemKey = sourceItem,
    };

    /// <summary>One film the second user watched on the older server only.</summary>
    private static void AddArchivedHistory(SnugshelfDbContext db)
    {
        var matched = new ImportSourceItem
        {
            ImportSourceId = Archived, SourceItemKey = "1:plex://synthetic/76197", SourceLibraryKey = "1", Kind = ImportItemKind.Movie, ItemId = ItemOf("76197"),
            Status = ImportMatchStatus.Matched, SourceExternalIds = """{"ids":{"tmdb":"5076197"},"episode":null}""", SourcePath = "/data/movies/S1/76197.mkv",
            Title = "movie 76197", IdentityHash = "4b93b7ed52fbd1b1f121fe9452ceb569b9ff67744e6979697d0fa826ea5be353",
        };
        db.AddRange(matched, new ImportSourceItemKey { ImportSourceItemId = matched.Id, Provider = "tmdb", Value = "5076197" }, new ImportRecord
        {
            ImportSourceItemId = matched.Id, UserId = Home, ImportedAt = SeededAt.AddDays(-35), LastPlayedAt = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000),
            SourceState = """{"watched":true,"watchedAt":"2023-11-14T22:13:20+00:00","lastPlayedAt":"2023-11-14T22:13:20+00:00","playCount":1,"positionTicks":0,"rating":null}""",
        });
        db.PlayEvents.Add(Play(Archived, Home, ItemOf("76197"), "71:1700000000", "1:plex://synthetic/76197"));
        db.UserItemStates.Add(new UserItemState
        {
            UserId = Home, ItemId = ItemOf("76197"), Watched = true, WatchedChangedAt = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), PlayCount = 1,
            LastPlayedAt = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000),
        });
    }

    private static void AddJobs(SnugshelfDbContext db)
    {
        const string RunParameters = """{"dryRun":false,"trigger":0,"watchlist":true,"self":null}""";
        string SelfParameters(string session) =>
            $$$"""{"dryRun":false,"trigger":0,"watchlist":false,"self":{"userId":"{{{Owner:D}}}","sourceType":"plex","tokenId":"{{{session}}}","parts":[0,1],"machineIdentifier":"{{{PlexScenario.MachineIdentifier}}}"}}""";
        Job Job(Guid id, JobState state, string parameters, DateTimeOffset createdAt, string? error = null) => new()
        {
            Id = id, Kind = "import-run", TargetType = "ImportSource", TargetId = Source, State = state, Parameters = parameters, CreatedAt = createdAt,
            StartedAt = state == JobState.Queued ? null : createdAt, FinishedAt = state == JobState.Queued ? null : createdAt, Error = error,
        };
        var imported = Job(Id(20), JobState.Succeeded, RunParameters, ImportedAt);
        imported.Progress = 1;
        db.AddRange(
            imported,
            Job(ExpiredSelfImport, JobState.Failed, SelfParameters(new string('1', 32)), ImportedAt.AddHours(1), "plex.token_expired"),
            Job(LimitedSelfImport, JobState.Failed, SelfParameters(new string('2', 32)), ImportedAt.AddHours(2), "plex.rate_limited"),
            Job(QueuedRun, JobState.Queued, RunParameters, SeededAt),
            Job(QueuedSelfImport, JobState.Queued, SelfParameters(new string('3', 32)), SeededAt),
            new ImportRun
            {
                Id = ImportedRun, ImportSourceId = Source, JobId = imported.Id, Trigger = ImportRunTrigger.Manual, Status = ImportRunStatus.Succeeded,
                StartedAt = ImportedAt, FinishedAt = ImportedAt,
                Report = $$$"""{"users":[{"sourceAccountKey":"1","userId":"{{{Owner:D}}}","imported":5,"unchanged":0,"unmatched":6,"conflicts":0,"plays":6,"parkedPlays":6},{"sourceAccountKey":"1001","userId":"{{{Home:D}}}","imported":2,"unchanged":0,"unmatched":6,"conflicts":0,"plays":6,"parkedPlays":6}],"libraries":[{"sourceLibraryKey":"1","libraryId":"{{{Movies:D}}}","items":5,"unmatched":1,"conflicts":0,"unmatchedRatio":0.2,"sourceLibraryName":"Filme"},{"sourceLibraryKey":"2","libraryId":"{{{Shows:D}}}","items":14,"unmatched":11,"conflicts":0,"unmatchedRatio":0.7857142857142857,"sourceLibraryName":"Serien"}],"accountsWithReadGaps":[],"baselineSet":true,"baselineNeedsConfirmation":false,"sourceResetSuspected":false,"playsWithoutSourceItem":0,"missingSourceItems":0,"accountsUnavailable":[],"unmatchedItems":[],"unmatchedItemsTruncated":false,"accountNames":{"1":"Besitzer","1001":"Heim"},"watchlist":{"onShelf":0,"wishes":1,"unchanged":0,"privateAccounts":[],"skipped":[],"skippedCount":0,"error":"plex.rate_limited"}}""",
            });
        db.SecurityAudits.Add(new SecurityAudit
        {
            Kind = SecurityAuditKind.From("ImportSourceArchived"), At = SeededAt.AddDays(-31),
            Detail = $$"""{"importSourceId":"{{Archived:D}}","type":"plex"}""",
        });
    }
}
