using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Metadata;

namespace Snugshelf.IntegrationTests.Addons.ArrUpgrade;

/// <summary>
/// What the image with the built-in Sonarr and Radarr code left in its database when it stopped in the middle of a cleanup
/// run: two instances per kind that share a folder (fixtures <c>arr/shared</c>), their targets and holdings, a sent, a
/// failed and an approved request, two armed rules, a movie of which the first of two files is deleted, and three open
/// unmonitor duties. Settings, keys, payloads and codes are literals of the stored format and must not follow renamed
/// constants. There is no <c>AddonState</c> row of <c>snugshelf.arr</c>.
/// </summary>
internal sealed record OldArrData(Guid Reader, Guid Radarr, Guid Radarr4K, Guid Sonarr, Guid Sonarr4K, Guid RadarrTarget, Guid DeletedFile, Guid RemainingFile,
    Guid Dune, Guid Candidate, Guid Sent, Guid Failed, Guid Approved)
{
    public const string WebhookSecret = "old-webhook-secret-of-radarr";

    public const string RadarrTargetSettings =
        """{"qualityProfileId":6,"rootFolderPath":"/movies","tags":[3],"minimumAvailability":"inCinemas","animeTags":[],"searchOnAdd":true,"tagRequestsWithUser":false}""";

    public const string SonarrTargetSettings =
        """{"qualityProfileId":4,"rootFolderPath":"/tv","tags":[7],"seriesType":"standard","seasonFolders":true,"animeQualityProfileId":8,"animeRootFolderPath":"/anime","animeTags":[2],"searchOnAdd":true,"tagRequestsWithUser":false}""";

    public static readonly DateTimeOffset SeededAt = new(2026, 12, 29, 18, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string MoviesFolder(string root) => Path.Combine(root, "media", "movies");

    public static string TvFolder(string root) => Path.Combine(root, "media", "tv");

    public static string File1080(string root) => Path.Combine(MoviesFolder(root), "Dune (2021)", "Dune (2021) - 1080p.mkv");

    public static string File2160(string root) => Path.Combine(MoviesFolder(root), "Dune (2021)", "Dune (2021) - 2160p.mkv");

    public static string ServiceSettings(string from, string to, bool removeEntryAfterDelete) =>
        $$"""{"pathMappings":[{"from":"{{from}}","to":{{JsonSerializer.Serialize(to)}}}],"removeEntryAfterDelete":{{(removeEntryAfterDelete ? "true" : "false")}}}""";

    public static string HashOf(string webhookSecret) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(webhookSecret)));

    /// <summary>The element of <c>CleanupCandidate.FilesDeleted</c> of a file an instance deleted.</summary>
    public static string DeletedFileJson(Guid file, string path, long size, string fileKey, Guid service, string entryKey) =>
        $$"""{"mediaFileId":"{{file:D}}","path":{{JsonSerializer.Serialize(path)}},"size":{{size}},"fileKey":"{{fileKey}}","serviceId":"{{service:D}}","entryKey":"{{entryKey}}"}""";

    /// <summary>
    /// Written on a running host, whose key ring protects the API keys. Without <paramref name="midDeletion"/> no cleanup run
    /// was going on, everything else is the same.
    /// </summary>
    public static async Task<OldArrData> SeedAsync(ItemHost host, bool midDeletion)
    {
        var root = host.Db.Root;
        await using var db = await host.ContextAsync();
        var reader = Person("reader", UserRole.User);
        var admin = Person("operator", UserRole.Admin);
        var movies = Library("Movies", "movies", MoviesFolder(root));
        var shows = Library("Shows", "shows", TvFolder(root));
        db.AddRange(reader, admin, movies, shows);
        db.UserLibraryAccess.AddRange(new[] { movies, shows }.Select(l => new UserLibraryAccess { UserId = reader.Id, LibraryId = l.Id }));

        var apiKey = ArrRows.ProtectApiKey(host.Host.Services, FakeArrHandler.ApiKey);
        ExternalService Service(string kind, string name, string url, string settings, string secret, int daysAgo) => new()
        {
            Id = Guid.CreateVersion7(SeededAt.AddDays(-daysAgo)), AddonId = "snugshelf.arr", Kind = kind, Name = name, BaseUrl = url,
            SecretEncrypted = apiKey, Settings = settings,
            WebhookSecretHash = HashOf(secret), Points = "request-backend,media-manager", CreatedAt = SeededAt.AddDays(-daysAgo),
        };
        var radarr = Service("radarr", "Radarr", "http://radarr.test", ServiceSettings("/movies", MoviesFolder(root), false), WebhookSecret, daysAgo: 40);
        var radarr4K = Service("radarr", "Radarr 4K", "http://radarr4k.test", ServiceSettings("/movies", MoviesFolder(root), true), "second", daysAgo: 39);
        var sonarr = Service("sonarr", "Sonarr", "http://sonarr.test/base", ServiceSettings("/tv", TvFolder(root), false), "third", daysAgo: 38);
        var sonarr4K = Service("sonarr", "Sonarr 4K", "http://sonarr4k.test", ServiceSettings("/tv", TvFolder(root), false), "fourth", daysAgo: 37);
        db.AddRange(radarr, radarr4K, sonarr, sonarr4K);

        ExternalServiceTarget Target(ExternalService service, string content, string name, string quality, string settings) => new()
        {
            ServiceId = service.Id, ContentKind = content, Name = name, Quality = quality, IsDefault = true, Settings = settings, CreatedAt = SeededAt.AddDays(-29),
        };
        var movieTarget = Target(radarr, "movie", "HD", "standard", RadarrTargetSettings);
        var showTarget = Target(sonarr, "series", "HD", "standard", SonarrTargetSettings);
        db.AddRange(movieTarget, showTarget,
            Target(radarr4K, "movie", "4K", "uhd",
                """{"qualityProfileId":9,"rootFolderPath":"/movies","tags":[],"minimumAvailability":"released","animeTags":[],"searchOnAdd":true,"tagRequestsWithUser":true}"""),
            Target(sonarr4K, "series", "4K", "uhd",
                """{"qualityProfileId":8,"rootFolderPath":"/tv","tags":[],"seriesType":"standard","seasonFolders":true,"animeTags":[],"searchOnAdd":false,"tagRequestsWithUser":false}"""));

        void AddHolding(ExternalService service, string content, string entry, string quality, List<int>? seasons, params (string Provider, string Id)[] ids)
        {
            var holding = new ExternalHolding
            {
                ServiceId = service.Id, ExternalEntryKey = entry, ContentKind = content, QualityKey = quality, HeldSeasons = seasons, SyncedAt = SeededAt,
            };
            db.Add(holding);
            db.AddRange(ids.Select(i => new ExternalHoldingCatalogueId { HoldingId = holding.Id, Provider = i.Provider, Key = i.Id }));
        }
        AddHolding(radarr, "movie", "51", "6", null, ("tmdb", "438631"));
        AddHolding(radarr4K, "movie", "61", "9", null, ("tmdb", "438631"));
        AddHolding(sonarr, "series", "71", "4", [1], ("tmdb", "37854"), ("tvdb", "81797"));
        AddHolding(sonarr4K, "series", "81", "8", [2], ("tmdb", "37854"), ("tvdb", "81797"));

        MediaRequest Request(DiscoverKind kind, string catalogueKey, string title, MediaRequestStatus status, ExternalServiceTarget target, int daysAgo) => new()
        {
            UserId = reader.Id, Kind = kind, CatalogueProvider = "tmdb", CatalogueKey = catalogueKey, Title = title, Status = status, TargetId = target.Id,
            DecidedByUserId = admin.Id, DecidedAt = SeededAt.AddDays(-2), CreatedAt = SeededAt.AddDays(-daysAgo),
        };
        var sent = Request(DiscoverKind.Show, "37854", "One Piece", MediaRequestStatus.Sent, showTarget, daysAgo: 3);
        sent.AlternateIds = new Dictionary<string, string> { ["tvdb"] = "81797" };
        sent.Seasons = [1, 2];
        sent.AiredEpisodes = new Dictionary<int, List<int>> { [1] = [1, 2], [2] = [1, 2] };
        (sent.AiredEpisodesAt, sent.SentAt) = (SeededAt.AddDays(-3), SeededAt.AddDays(-2));
        (sent.ServiceId, sent.ExternalEntryKey) = (sonarr.Id, "71");
        var failed = Request(DiscoverKind.Movie, "603", "The Matrix", MediaRequestStatus.Failed, movieTarget, daysAgo: 4);
        failed.FailureCode = "media_request.arr_unreachable";
        var approved = Request(DiscoverKind.Movie, "550", "Fight Club", MediaRequestStatus.Approved, movieTarget, daysAgo: 5);
        approved.TargetSettings = """{"qualityProfileId":9,"rootFolderPath":"/movies-uhd","tags":[5]}""";
        db.AddRange(sent, failed, approved);

        var dune = new Item
        {
            LibraryId = movies.Id, Kind = ItemKind.FromStored("movie"), Title = "Dune", SortTitle = "Dune", Year = 2021, AddedAt = SeededAt.AddYears(-3),
            AddedAtSource = AddedAtSource.Scan, CreatedAt = SeededAt.AddYears(-3), UpdatedAt = SeededAt,
        };
        db.AddRange(dune, new ExternalId { ItemId = dune.Id, Provider = "tmdb", Value = "438631" });
        Guid AddFile(string path, long size, int width, int height)
        {
            var version = new MediaVersion { ItemId = dune.Id, Container = "mkv", Width = width, Height = height, Runtime = TimeSpan.FromMinutes(155) };
            var file = new MediaFile
            {
                MediaVersionId = version.Id, LibraryFolderId = movies.Folders[0].Id, Path = path, Size = size, MTime = SeededAt, ChaptersProbedAt = SeededAt,
            };
            db.AddRange(version, file, new MediaStream
            {
                MediaFileId = file.Id, Index = 0, Type = MediaStreamType.Video, Codec = "h264", Profile = "High", Level = 41, BitDepth = 8, Width = width,
                Height = height, FrameRate = 24,
            });
            return file.Id;
        }
        var deletedFile = AddFile(File1080(root), 6_100_000_051, 1920, 1080);
        var remainingFile = AddFile(File2160(root), 31_000_000_061, 3840, 2160);

        var rule = ArmedRule("Old movies", CleanupScope.Movie, CleanupAction.DeleteViaManager,
            """{"group":"and","children":[{"field":"addedDaysAgo","op":">","value":365}]}""");
        var monitoredRule = ArmedRule("Unmonitored shows", CleanupScope.Show, CleanupAction.MoveToTrash,
            """{"group":"and","children":[{"field":"inArrMonitored","op":"=","value":false}]}""");
        var job = new Job
        {
            Kind = "cleanup-run", TargetType = "CleanupRule", TargetId = rule.Id, State = JobState.Running, Parameters = """{"trigger":"Schedule"}""",
            CreatedAt = SeededAt, StartedAt = SeededAt,
        };
        var run = new CleanupRun { RuleId = rule.Id, JobId = job.Id, Trigger = CleanupRunTrigger.Schedule, Matched = 1, StartedAt = SeededAt };
        var candidate = new CleanupCandidate
        {
            ItemId = dune.Id, LibraryId = movies.Id, State = CleanupCandidateState.Executing, Action = CleanupAction.DeleteViaManager,
            Step = CleanupStep.FilesDeleting, DeleteAt = SeededAt, Bytes = 37_100_000_112, RunId = run.Id, CreatedAt = SeededAt.AddDays(-7), ChangedAt = SeededAt,
            FilesDeleted = $"[{DeletedFileJson(deletedFile, File1080(root), 6_100_000_051, "511", radarr.Id, "51")}]",
        };
        db.AddRange(rule, monitoredRule, new CleanupRuleLibrary { RuleId = rule.Id, LibraryId = movies.Id },
            new CleanupRuleLibrary { RuleId = monitoredRule.Id, LibraryId = shows.Id });
        if (midDeletion)
            db.AddRange(job, run, candidate, new CleanupCandidateRule { CandidateId = candidate.Id, RuleId = rule.Id });

        db.AddRange(
            new ExternalPendingAction
            {
                ServiceId = sonarr4K.Id, ActionKind = "unmonitor-season", Payload = """{"seriesId":81,"seasonNumber":2,"episodeIds":[8201,8202]}""",
                LibraryId = shows.Id, CreatedAt = SeededAt.AddDays(-2), Attempts = 2, LastError = "arr.unreachable",
            },
            new ExternalPendingAction
            {
                ServiceId = sonarr.Id, ActionKind = "unmonitor-episode", Payload = """{"seriesId":71,"episodeIds":[7101]}""", LibraryId = shows.Id,
                CreatedAt = SeededAt.AddDays(-1),
            },
            new ExternalPendingAction
            {
                ServiceId = radarr.Id, ActionKind = "unmonitor-movie", Payload = """{"movieId":51}""", LibraryId = movies.Id,
                CandidateId = midDeletion ? candidate.Id : null, CreatedAt = SeededAt,
            });

        db.SecurityAudits.AddRange(new[] { radarr, radarr4K, sonarr, sonarr4K }.Select(s => new SecurityAudit
        {
            Kind = SecurityAuditKind.From("ArrWebhookSecretIssued"), ActorId = admin.Id, Ip = "192.0.2.7", At = s.CreatedAt,
            Detail = $$"""{"arrInstanceId":"{{s.Id:D}}","renewed":false}""",
        }));
        db.CleanupAuditEntries.Add(new CleanupAuditEntry
        {
            Action = CleanupAuditAction.Unmonitored, At = SeededAt.AddDays(-10), Detail = $$"""{"arrInstanceId":"{{radarr.Id:D}}","kind":"Movie"}""",
        });
        await db.SaveChangesAsync(Ct);
        return new OldArrData(reader.Id, radarr.Id, radarr4K.Id, sonarr.Id, sonarr4K.Id, movieTarget.Id, deletedFile, remainingFile, dune.Id, candidate.Id,
            sent.Id, failed.Id, approved.Id);
    }

    private static User Person(string name, UserRole role) => new() { Name = name, NameKey = User.NormalizeName(name), Role = role, CreatedAt = SeededAt.AddDays(-60) };

    private static Library Library(string name, string type, string folder)
    {
        var library = new Library { Name = name, Type = type, Settings = "{}", CreatedAt = SeededAt.AddDays(-60) };
        library.Folders.Add(new LibraryFolder { Path = folder, InitialScanCompletedAt = SeededAt.AddDays(-60) });
        return library;
    }

    private static CleanupRule ArmedRule(string name, CleanupScope scope, CleanupAction action, string conditions) => new()
    {
        Name = name, NameKey = User.NormalizeName(name), DryRun = false, ArmedAt = SeededAt.AddDays(-20), Scope = scope, Action = action,
        Conditions = conditions, CreatedAt = SeededAt.AddDays(-20), ChangedAt = SeededAt.AddDays(-20),
    };
}
