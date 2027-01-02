using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Cleanup;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Cleanup.Rules;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.Integrations.Sync;
using Snugshelf.LibraryTypes.Video;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Addons.ArrUnavailable;

/// <summary>
/// What an <see cref="ArrOffScene"/> stores while the addon is loaded. Movies: "Paper Lanterns" (2020, two files of
/// Radarr), "Distant Bells" (2019, Radarr) and "Own Cut" (1990, no manager knows it); show "Tidal Hours" (Sonarr) with
/// three episode files. Five armed rules, a candidate whose deletion had begun, one whose deletion had not, one announced
/// by an *arr rule and a direct rule together, a duty at Radarr, a request in every open state and the synced holdings.
/// </summary>
internal sealed class ArrOffSeed
{
    public const int LateGraceDays = 60;

    private ArrOffSeed(ArrOffScene scene) => _scene = scene;

    private readonly ArrOffScene _scene;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public Guid PaperLanterns { get; private set; }

    public Guid DistantBells { get; private set; }

    public Guid OwnCut { get; private set; }

    public Guid SpringTide { get; private set; }

    public string PaperLanternsFile { get; private set; } = "";

    public string OwnCutFile { get; private set; } = "";

    public string SpringTideFile { get; private set; } = "";

    /// <summary><c>DeleteViaArr</c> for movies after 2018, no grace.</summary>
    public Guid MoviesViaArr { get; private set; }

    /// <summary><c>DeleteViaArr</c> for every episode, no grace.</summary>
    public Guid EpisodesViaArr { get; private set; }

    /// <summary>Reports movies *arr monitors; deletes nothing.</summary>
    public Guid Monitored { get; private set; }

    /// <summary><c>DeleteFiles</c> for movies before 2000, no grace.</summary>
    public Guid Direct { get; private set; }

    /// <summary><c>DeleteFiles</c> for movies of 2019 with <see cref="LateGraceDays"/>.</summary>
    public Guid DirectLate { get; private set; }

    public Guid Begun { get; private set; }

    public Guid Untouched { get; private set; }

    public Guid Shared { get; private set; }

    public DateTimeOffset SharedDeleteAt { get; private set; }

    public Guid Duty { get; private set; }

    public Guid Jane { get; private set; }

    public Guid Pending { get; private set; }

    public Guid Approved { get; private set; }

    public Guid Failed { get; private set; }

    public Guid Sent { get; private set; }

    public IReadOnlyList<Guid> ArrRules => [MoviesViaArr, EpisodesViaArr, Monitored];

    public IReadOnlyList<Guid> DirectRules => [Direct, DirectLate];

    public static FakeWeb Tmdb()
    {
        var web = new FakeWeb();
        foreach (var (id, title, date) in new[]
                 {
                     (603, "The Matrix", "1999-03-31"), (550, "Fight Club", "1999-10-15"), (680, "Pulp Fiction", "1994-09-10"),
                     (13, "Forrest Gump", "1994-06-23"), (800032, "Distant Bells", "2019-02-01"),
                 })
        {
            web.Json($"/3/movie/{id}", $$"""{"id": {{id}}, "title": "{{title}}", "release_date": "{{date}}", "original_language": "en", "genres": [{"id": 18}]}""");
        }
        return web
            .Json("/3/tv/91041", """
                {"id": 91041, "name": "Tidal Hours", "first_air_date": "2021-01-04", "original_language": "en", "genres": [{"id": 18}],
                 "external_ids": {"tvdb_id": 360041},
                 "seasons": [{"season_number": 2, "name": "Season 2", "episode_count": 2, "air_date": "2022-01-03"}]}
                """)
            .Json("/3/tv/91041/season/2", """{"episodes": [{"episode_number": 1, "air_date": "2022-01-03"}, {"episode_number": 2, "air_date": "2022-01-10"}]}""");
    }

    public static async Task<ArrOffSeed> AddAsync(ArrOffScene scene)
    {
        var seed = new ArrOffSeed(scene);
        await seed.AddItemsAsync();
        await seed.AddRulesAsync();
        await seed.AddCandidatesAsync();
        await seed.AddRequestsAsync();
        return seed;
    }

    private async Task AddItemsAsync()
    {
        var added = _scene.Clock.GetUtcNow().AddDays(-400);
        await using var db = await _scene.Host.ContextAsync();
        var folders = await db.LibraryFolders.ToDictionaryAsync(f => f.LibraryId, f => f.Id, Ct);
        Item Add(Guid library, ItemKind kind, string title, int? year = null, Guid? parent = null, int? index = null, int? season = null)
        {
            var item = new Item
            {
                LibraryId = library, Kind = kind, Title = title, SortTitle = title, Year = year, ParentId = parent, IndexNumber = index,
                ParentIndexNumber = season, AddedAt = added, AddedAtSource = AddedAtSource.Scan, CreatedAt = added, UpdatedAt = added,
            };
            db.Items.Add(item);
            return item;
        }
        string AddFile(Item item, string path, long? size = null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "media of " + item.Title);
            var version = new MediaVersion { ItemId = item.Id };
            db.AddRange(version, new MediaFile
            {
                MediaVersionId = version.Id, Path = path, Size = size ?? new FileInfo(path).Length, MTime = added, LibraryFolderId = folders[item.LibraryId],
            });
            return path;
        }
        string AddArrFile(Item item, JsonArray files, int id)
        {
            var file = files.Single(f => (int)f!["id"]! == id)!;
            return AddFile(item, _scene.Scenario.Local((string)file["path"]!)!, (long)file["size"]!);
        }

        var lanterns = Add(_scene.Movies, VideoKinds.Movie, "Paper Lanterns", 2020);
        db.ExternalIds.Add(new ExternalId { ItemId = lanterns.Id, Provider = "tmdb", Value = "800031" });
        PaperLanternsFile = AddArrFile(lanterns, _scene.Scenario.MovieFiles, 311);
        AddArrFile(lanterns, _scene.Scenario.MovieFiles, 312);
        // Without its TMDB id, so on Discover only the holding tells that the title is there.
        var bells = Add(_scene.Movies, VideoKinds.Movie, "Distant Bells", 2019);
        AddArrFile(bells, _scene.Scenario.MovieFiles, 321);
        var own = Add(_scene.Movies, VideoKinds.Movie, "Own Cut", 1990);
        OwnCutFile = AddFile(own, Path.Combine(_scene.MovieFolder, "Own Cut (1990)", "Own Cut (1990).mkv"));

        var show = Add(_scene.Shows, VideoKinds.Show, "Tidal Hours", 2021);
        db.ExternalIds.Add(new ExternalId { ItemId = show.Id, Provider = "tvdb", Value = "360041" });
        var first = Add(_scene.Shows, VideoKinds.Season, "Season 1", parent: show.Id, index: 1);
        var second = Add(_scene.Shows, VideoKinds.Season, "Season 2", parent: show.Id, index: 2);
        AddArrFile(Add(_scene.Shows, VideoKinds.Episode, "Low Water", parent: first.Id, index: 1, season: 1), _scene.Scenario.EpisodeFiles, 411);
        AddArrFile(Add(_scene.Shows, VideoKinds.Episode, "Undertow", parent: first.Id, index: 2, season: 1), _scene.Scenario.EpisodeFiles, 412);
        var spring = Add(_scene.Shows, VideoKinds.Episode, "Spring Tide", parent: second.Id, index: 1, season: 2);
        SpringTideFile = AddArrFile(spring, _scene.Scenario.EpisodeFiles, 421);
        await db.SaveChangesAsync(Ct);
        (PaperLanterns, DistantBells, OwnCut, SpringTide) = (lanterns.Id, bells.Id, own.Id, spring.Id);
    }

    private static CleanupConditionNode Year(string op, int year) => Leaf(CleanupConditionFields.ReleaseYear, op, year);

    private async Task AddRulesAsync()
    {
        MoviesViaArr = await ArmedRuleAsync("Movies via arr", CleanupScope.Movie, CleanupAction.DeleteViaManager, _scene.Movies,
            And(AddedOver(30), Year(CleanupConditionOps.Greater, 2018)));
        EpisodesViaArr = await ArmedRuleAsync("Episodes via arr", CleanupScope.Episode, CleanupAction.DeleteViaManager, _scene.Shows, And(AddedOver(30)));
        Monitored = await ArmedRuleAsync("Monitored", CleanupScope.Movie, CleanupAction.NotifyOnly, _scene.Movies,
            And(AddedOver(30), Leaf(CleanupConditionFields.ManagerMonitored, CleanupConditionOps.Equal, true)));
        Direct = await ArmedRuleAsync("Direct", CleanupScope.Movie, CleanupAction.DeleteFiles, _scene.Movies,
            And(AddedOver(30), Year(CleanupConditionOps.Less, 2000)));
        DirectLate = await ArmedRuleAsync("Direct late", CleanupScope.Movie, CleanupAction.DeleteFiles, _scene.Movies,
            And(AddedOver(30), Year(CleanupConditionOps.Greater, 2018), Year(CleanupConditionOps.Less, 2020)), LateGraceDays);
    }

    private async Task<Guid> ArmedRuleAsync(string name, CleanupScope scope, CleanupAction action, Guid library, CleanupConditionNode conditions, int graceDays = 0)
    {
        var rule = await _scene.Host.CreateRuleAsync(new CleanupRuleInput(Name: name, Scope: scope, Conditions: conditions, Action: action,
            GraceDays: graceDays, Schedule: ArrOffScene.Never, LibraryIds: [library]));
        Assert.False((await ArmAsync(rule.Id)).DryRun);
        return rule.Id;
    }

    public async Task<CleanupRuleView> ArmAsync(Guid rule) =>
        await _scene.Host.ReadAsync<CleanupRuleView>(await _scene.Host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule}/arm"));

    private async Task AddCandidatesAsync()
    {
        Begun = await CandidateAsync(PaperLanterns, _scene.Movies, CleanupStep.FilesDeleting, MoviesViaArr);
        Untouched = await CandidateAsync(SpringTide, _scene.Shows, CleanupStep.None, EpisodesViaArr);
        Shared = await CandidateAsync(DistantBells, _scene.Movies, null, MoviesViaArr, DirectLate);
        await using var db = await _scene.Host.ContextAsync();
        var shared = await db.CleanupCandidates.AsNoTracking().SingleAsync(c => c.Id == Shared, Ct);
        Assert.Equal((CleanupAction.DeleteViaManager, _scene.Clock.GetUtcNow().AddDays(LateGraceDays)), (shared.Action, shared.DeleteAt));
        SharedDeleteAt = shared.DeleteAt;
        var duty = ArrRows.Unmonitor(_scene.Radarr.Instance.Id, ArrRows.UnmonitorMovie, """{"movieId":32}""");
        duty.CreatedAt = _scene.Clock.GetUtcNow();
        db.ExternalPendingActions.Add(duty);
        await db.SaveChangesAsync(Ct);
        Duty = duty.Id;
    }

    /// <summary>A candidate of <paramref name="rules"/>, taken up to <paramref name="executing"/> as a run that was cut off leaves it.</summary>
    private async Task<Guid> CandidateAsync(Guid item, Guid library, CleanupStep? executing, params Guid[] rules)
    {
        var now = _scene.Clock.GetUtcNow();
        var candidates = _scene.Services.GetRequiredService<ICleanupCandidates>();
        await using var db = await _scene.Host.ContextAsync();
        foreach (var id in rules)
        {
            var rule = await db.CleanupRules.SingleAsync(r => r.Id == id, Ct);
            await candidates.CreateOrMergeAsync(db, rule, [new CleanupMatch(item, null, library, "item", 1, [], [])], now, Ct);
            await db.SaveChangesAsync(Ct);
        }
        var candidate = await db.CleanupCandidates.Where(c => c.ItemId == item).Select(c => c.Id).SingleAsync(Ct);
        if (executing is not { } step)
            return candidate;
        var run = new CleanupRun { RuleId = rules[0], StartedAt = now };
        db.CleanupRuns.Add(run);
        await db.SaveChangesAsync(Ct);
        await candidates.BeginExecutingAsync(db, candidate, run.Id, now, Ct);
        await db.SaveChangesAsync(Ct);
        if (step != CleanupStep.None)
        {
            await candidates.AdvanceAsync(db, candidate, step, now, Ct);
            await db.SaveChangesAsync(Ct);
        }
        return candidate;
    }

    private async Task AddRequestsAsync()
    {
        var movies = await TargetAsync(_scene.Radarr, new { name = "HD", isDefault = true, qualityProfileId = 6, rootFolderPath = "/movies", tags = Array.Empty<int>(), minimumAvailability = "released", searchOnAdd = true });
        var shows = await TargetAsync(_scene.Sonarr, new { name = "TV", isDefault = true, qualityProfileId = 4, rootFolderPath = "/tv", tags = Array.Empty<int>(), seriesType = "standard", seasonFolders = true, searchOnAdd = true });
        var synced = await _scene.Services.GetRequiredService<HoldingsSync>().RunAsync(Ct);
        Assert.Equal((3, 2), (synced.Inserted, synced.InstancesSynced.Count));

        var now = _scene.Clock.GetUtcNow();
        await using (var db = await _scene.Host.ContextAsync())
        {
            var jane = new User { Name = "jane", NameKey = User.NormalizeName("jane"), Role = UserRole.User, CanRequest = true, CreatedAt = now };
            db.Users.Add(jane);
            await db.SaveChangesAsync(Ct);
            Jane = jane.Id;
        }
        var pending = await _scene.Host.ReadAsync<JsonObject>(await _scene.Host.SendAsync(HttpMethod.Post, "/requests", Movie("603"), Jane));
        Assert.Equal("pending", (string)pending["status"]!);
        Pending = pending["id"]!.GetValue<Guid>();
        Approved = await RequestAsync("550", "Fight Club", MediaRequestStatus.Approved, movies);
        Failed = await RequestAsync("680", "Pulp Fiction", MediaRequestStatus.Failed, movies, r => r.FailureCode = ArrSeam.SendUnreachable);
        Sent = await RequestAsync("91041", "Tidal Hours", MediaRequestStatus.Sent, shows, r =>
        {
            (r.Kind, r.Seasons, r.AlternateIds) = (DiscoverKind.Show, [2], new Dictionary<string, string> { ["tvdb"] = "360041" });
            (r.ServiceId, r.ExternalEntryKey, r.SentAt) = (_scene.Sonarr.Instance.Id, "41", now);
        });
    }

    public static object Movie(string tmdbId) => new { kind = "movie", catalogueId = "tmdb:" + tmdbId, is4K = false };

    private async Task<Guid> TargetAsync(ArrCreatedData instance, object body) =>
        (await _scene.Host.ReadAsync<ArrTargetData>(
            await _scene.Host.SendAsync(HttpMethod.Post, $"/integrations/arr/{instance.Instance.Id}/targets", body), HttpStatusCode.Created)).Id;

    private async Task<Guid> RequestAsync(string key, string title, MediaRequestStatus status, Guid target, Action<MediaRequest>? change = null)
    {
        var now = _scene.Clock.GetUtcNow();
        var request = new MediaRequest
        {
            UserId = Jane, Kind = DiscoverKind.Movie, CatalogueProvider = "tmdb", CatalogueKey = key, Title = title, Status = status, TargetId = target,
            CreatedAt = now, DecidedAt = now,
        };
        change?.Invoke(request);
        await using var db = await _scene.Host.ContextAsync();
        db.MediaRequests.Add(request);
        await db.SaveChangesAsync(Ct);
        return request.Id;
    }

    public async Task<Dictionary<Guid, (bool DryRun, string? Reason)>> RulesAsync()
    {
        await using var db = await _scene.Host.ContextAsync();
        return await db.CleanupRules.AsNoTracking().ToDictionaryAsync(r => r.Id, r => (r.DryRun, r.DryRunReason), Ct);
    }

    public async Task<CleanupCandidate> CandidateAsync(Guid id)
    {
        await using var db = await _scene.Host.ContextAsync();
        return await db.CleanupCandidates.AsNoTracking().SingleAsync(c => c.Id == id, Ct);
    }

    /// <summary>The duty at Radarr, <c>null</c> once it is done.</summary>
    public async Task<(int Attempts, string? LastError)?> DutyAsync()
    {
        await using var db = await _scene.Host.ContextAsync();
        return await db.ExternalPendingActions.AsNoTracking().SingleOrDefaultAsync(a => a.Id == Duty, Ct) is { } duty ? (duty.Attempts, duty.LastError) : null;
    }

    public async Task<long> VersionAsync(Guid request)
    {
        await using var db = await _scene.Host.ContextAsync();
        return await db.MediaRequests.Where(r => r.Id == request).Select(r => r.Version).SingleAsync(Ct);
    }

    public async Task<Dictionary<Guid, MediaRequestStatus>> RequestStatesAsync()
    {
        await using var db = await _scene.Host.ContextAsync();
        return await db.MediaRequests.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Status, Ct);
    }
}
