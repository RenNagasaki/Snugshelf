using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Integrations.Registries;

namespace Snugshelf.IntegrationTests.Requests;

/// <summary>
/// Held titles as Discover and the request flow read them (<see cref="IHeldTitles"/>, D148, decision 7 of plan
/// <c>m8-ext-requests-managers</c>): the quality the service's backend derives at read time, the age cutoff, the alternate
/// ids only of providers the backend declares, holdings of inactive services ignored, ordinal entry order and id lists
/// beyond the SQLite variable limit, on both providers.
/// </summary>
public sealed class HoldingQueriesTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Now => RequestRig.Start;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Quality_follows_the_current_targets_without_a_new_sync(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var (radarr, _) = await rig.RadarrAsync();
        var uhd = await rig.TargetAsync(radarr, new { name = "UHD", is4K = true, isDefault = true, qualityProfileId = 9, rootFolderPath = "/movies" });
        await SeedAsync(rig, Row(radarr, 31, DiscoverKind.Movie, "603", profile: 9), Row(radarr, 32, DiscoverKind.Movie, "550", profile: 6));

        var held = await Held(rig).HeldAsync([(DiscoverKind.Movie, T("603")), (DiscoverKind.Movie, T("550"))], Ct);
        Assert.Equal([new HeldTitle(true, radarr, "31", null)], held[(DiscoverKind.Movie, T("603"))]);
        Assert.Equal([new HeldTitle(false, radarr, "32", null)], held[(DiscoverKind.Movie, T("550"))]);

        await using (var db = await rig.Running.ContextAsync())
        {
            var uhdTarget = await db.ExternalServiceTargets.SingleAsync(t => t.Id == uhd, Ct);
            var settings = JsonNode.Parse(uhdTarget.Settings)!.AsObject();
            settings["qualityProfileId"] = 6;
            uhdTarget.Settings = settings.ToJsonString();
            await db.SaveChangesAsync(Ct);
        }

        held = await Held(rig).HeldAsync([(DiscoverKind.Movie, T("603")), (DiscoverKind.Movie, T("550"))], Ct);
        Assert.Equal([new HeldTitle(false, radarr, "31", null)], held[(DiscoverKind.Movie, T("603"))]);
        Assert.Equal([new HeldTitle(true, radarr, "32", null)], held[(DiscoverKind.Movie, T("550"))]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Old_rows_and_rows_of_instances_without_targets_are_left_out(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var (radarr, _) = await rig.RadarrAsync();
        var bare = await rig.InstanceAsync(ArrApp.Radarr, "bare.test");
        await SeedAsync(rig,
            Row(radarr, 31, DiscoverKind.Movie, "603", syncedAt: Now - TimeSpan.FromHours(23)),
            Row(radarr, 32, DiscoverKind.Movie, "550", syncedAt: Now - TimeSpan.FromHours(25)),
            Row(bare, 33, DiscoverKind.Movie, "550"));

        var held = await Held(rig).HeldAsync([(DiscoverKind.Movie, T("603")), (DiscoverKind.Movie, T("550"))], Ct);

        Assert.Equal([(DiscoverKind.Movie, T("603"))], held.Keys);
        Assert.Empty(await ForTitleAsync(rig, DiscoverKind.Movie, "550", null));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_show_without_tmdb_id_is_found_by_tvdb_id_for_one_title_only(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var (sonarr, _) = await rig.SonarrAsync();
        await SeedAsync(rig, Row(sonarr, 41, DiscoverKind.Show, null, tvdbId: "121361", profile: 4, seasons: [1, 2]));

        var found = Assert.Single(await ForTitleAsync(rig, DiscoverKind.Show, "1399", "121361"));
        Assert.Equal((false, sonarr, "41"), (found.Is4K, found.ServiceId, found.EntryKey));
        Assert.Equal([1, 2], found.Seasons);
        Assert.Empty(await ForTitleAsync(rig, DiscoverKind.Show, "1399", null));
        Assert.Empty(await Held(rig).HeldAsync([(DiscoverKind.Show, T("1399"))], Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Held_titles_come_in_ordinal_entry_order_a_tvdb_only_series_is_found_and_the_cutoff_is_24_hours(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var (sonarr, _) = await rig.SonarrAsync();
        await SeedAsync(rig,
            Row(sonarr, 10, DiscoverKind.Show, "1399", tvdbId: "121361", profile: 4, seasons: [1]),
            Row(sonarr, 9, DiscoverKind.Show, "1399", profile: 4, seasons: [2], syncedAt: Now - ExternalHolding.MaxAge),
            Row(sonarr, 11, DiscoverKind.Show, "1399", profile: 4, seasons: [3], syncedAt: Now - ExternalHolding.MaxAge - TimeSpan.FromSeconds(1)),
            Row(sonarr, 8, DiscoverKind.Show, null, tvdbId: "999", profile: 4, seasons: [1]));

        Assert.Equal(["10", "9"], (await ForTitleAsync(rig, DiscoverKind.Show, "1399", "121361")).Select(h => h.EntryKey));
        Assert.Equal(["10", "9"], (await Held(rig).HeldAsync([(DiscoverKind.Show, T("1399"))], Ct))[(DiscoverKind.Show, T("1399"))].Select(h => h.EntryKey));
        var tvdbOnly = Assert.Single(await ForTitleAsync(rig, DiscoverKind.Show, "4242", "999"));
        Assert.Equal((false, sonarr, "8"), (tvdbOnly.Is4K, tvdbOnly.ServiceId, tvdbOnly.EntryKey));
        Assert.Equal([1], tvdbOnly.Seasons);
        Assert.Empty(await ForTitleAsync(rig, DiscoverKind.Movie, "4242", "999"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Alternate_ids_match_only_for_providers_the_services_backend_declares(DatabaseKind kind)
    {
        var shelf = new ShelfBackend();
        await using var rig = await RequestRig.StartAsync(kind, postgres, s => s.AddSingleton<IBuiltInRequestBackend>(shelf));
        var (sonarr, _) = await rig.SonarrAsync();
        var service = await ShelfServiceAsync(rig);
        await SeedAsync(rig,
            Holding(service, "s-1", ServiceRules.Series, "std", [1], ("tvdb", "121361")),
            Holding(service, "s-2", ServiceRules.Series, "uhd", [2], ("imdb", "tt0944947")),
            Holding(service, "s-3", ServiceRules.Series, "std", [3], ("tmdb", "1399")),
            Row(sonarr, 41, DiscoverKind.Show, null, tvdbId: "121361", profile: 4, seasons: [4]));

        var held = await Held(rig).HeldForTitleAsync(DiscoverKind.Show, T("1399"),
            new Dictionary<string, string> { ["tvdb"] = "121361", ["imdb"] = "tt0944947" }, Ct);

        // Sonarr declares tvdb, the shelf only imdb: the shelf's tvdb-only row s-1 is not this title.
        Assert.Equal(
            [(false, sonarr, "41", "4"), (true, service, "s-2", "2"), (false, service, "s-3", "3")],
            held.Select(h => (h.Is4K, h.ServiceId, h.EntryKey, string.Join(',', h.Seasons!))));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Holdings_of_inactive_services_and_qualities_the_backend_cannot_tell_are_ignored(DatabaseKind kind)
    {
        var shelf = new ShelfBackend();
        await using var rig = await RequestRig.StartAsync(kind, postgres, s => s.AddSingleton<IBuiltInRequestBackend>(shelf));
        var (radarr, _) = await rig.RadarrAsync();
        var service = await ShelfServiceAsync(rig);
        await SeedAsync(rig,
            Holding(service, "m-1", ServiceRules.Movie, "std", null, ("tmdb", "603")),
            Holding(service, "m-2", ServiceRules.Movie, "odd", null, ("tmdb", "603")),
            Row(radarr, 31, DiscoverKind.Movie, "603"));

        Assert.Equal([new HeldTitle(false, radarr, "31", null), new HeldTitle(false, service, "m-1", null)],
            await ForTitleAsync(rig, DiscoverKind.Movie, "603", null));

        shelf.Active = false;

        Assert.Equal([new HeldTitle(false, radarr, "31", null)], await ForTitleAsync(rig, DiscoverKind.Movie, "603", null));
        Assert.Equal([new HeldTitle(false, radarr, "31", null)], (await Held(rig).HeldAsync([(DiscoverKind.Movie, T("603"))], Ct))[(DiscoverKind.Movie, T("603"))]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Long_id_lists_are_read_in_blocks(DatabaseKind kind)
    {
        await using var rig = await RequestRig.StartAsync(kind, postgres);
        var (radarr, _) = await rig.RadarrAsync();
        await SeedAsync(rig, [.. Enumerable.Range(1, 1200).Select(i => Row(radarr, i, DiscoverKind.Movie, $"{100000 + i}"))]);
        var keys = Enumerable.Range(1, 1200).Select(i => (DiscoverKind.Movie, T($"{100000 + i}"))).ToList();

        var held = await Held(rig).HeldAsync(keys, Ct);

        Assert.Equal(1200, held.Count);
        Assert.Equal([new HeldTitle(false, radarr, "1200", null)], held[(DiscoverKind.Movie, T("101200"))]);
    }

    private static IHeldTitles Held(RequestRig rig) => rig.Running.Host.Services.GetRequiredService<IHeldTitles>();

    private static Task<IReadOnlyList<HeldTitle>> ForTitleAsync(RequestRig rig, DiscoverKind kind, string tmdb, string? tvdb) =>
        Held(rig).HeldForTitleAsync(kind, T(tmdb), tvdb is null ? null : new Dictionary<string, string> { ["tvdb"] = tvdb }, Ct);

    private static ArrHoldingSeed Row(
        Guid instance, int entryId, DiscoverKind kind, string? tmdbId, int profile = 6, string? tvdbId = null, List<int>? seasons = null,
        DateTimeOffset? syncedAt = null) => ArrRows.Holding(instance, entryId, kind, tmdbId, tvdbId, profile, seasons, syncedAt ?? Now);

    private static ArrHoldingSeed Holding(Guid service, string entryKey, string contentKind, string qualityKey, List<int>? seasons,
        params (string Provider, string Key)[] ids)
    {
        var holding = new ExternalHolding
        {
            ServiceId = service, ExternalEntryKey = entryKey, ContentKind = contentKind, QualityKey = qualityKey, HeldSeasons = seasons, SyncedAt = Now,
        };
        return new ArrHoldingSeed(holding, [.. ids.Select(i => new ExternalHoldingCatalogueId { HoldingId = holding.Id, Provider = i.Provider, Key = i.Key })]);
    }

    private static async Task<Guid> ShelfServiceAsync(RequestRig rig)
    {
        await using var db = await rig.ContextAsync();
        var service = new ExternalService
        {
            AddonId = ShelfBackend.Addon, Kind = ShelfBackend.ServiceKind, Name = "Shelf", BaseUrl = "http://shelf.test", SecretEncrypted = "",
            Points = "request-backend", CreatedAt = Now,
        };
        db.ExternalServices.Add(service);
        db.ExternalServiceTargets.AddRange(new[] { ServiceRules.Movie, ServiceRules.Series }.Select(kind => new ExternalServiceTarget
        {
            ServiceId = service.Id, ContentKind = kind, Name = "Shelf " + kind, Quality = ExternalQuality.Standard, CreatedAt = Now,
        }));
        await db.SaveChangesAsync(Ct);
        return service.Id;
    }

    private static async Task SeedAsync(RequestRig rig, params ArrHoldingSeed[] rows)
    {
        await using var db = await rig.Running.ContextAsync();
        foreach (var row in rows)
            row.AddTo(db);
        await db.SaveChangesAsync(Ct);
    }

    private static CatalogueId T(string key) => CatalogueId.Create("tmdb", key);

    /// <summary>
    /// A built-in request backend of addon <see cref="Addon"/>: movies and series of the <c>tmdb</c> catalogue, series looked up
    /// also by <c>imdb</c> (not <c>tvdb</c>); quality key <c>uhd</c> is UHD, <c>std</c> standard, anything else cannot be told.
    /// </summary>
    private sealed class ShelfBackend : IBuiltInRequestBackend
    {
        public const string Addon = "org.example.shelf";

        public const string ServiceKind = "shelf";

        public bool Active { get; set; } = true;

        public string AddonId => Addon;

        public string Kind => ServiceKind;

        public IReadOnlyList<string> ContentKinds => [ServiceRules.Movie, ServiceRules.Series];

        public IReadOnlyList<RequestCatalogueSupport> CatalogueSupport =>
            [new(ServiceRules.Movie, ["tmdb"], [], []), new(ServiceRules.Series, ["tmdb"], ["imdb"], [])];

        public RequestValidation ValidateTargetSettings(string settingsJson) => RequestValidation.Valid(settingsJson);

        public RequestValidation ValidateOverrides(string overridesJson) => RequestValidation.Valid(overridesJson);

        public bool IsActive(IReadOnlyList<RequestServiceState> services) => Active && services.Any(s => s.TargetCounts.Values.Any(c => c > 0));

        public Task<RequestSendOutcome> SendAsync(RequestSendContext context, CancellationToken cancellationToken) =>
            Task.FromResult(RequestSendOutcome.Failed("unused", "Not sent in these tests."));

        public Task<RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>> GetEntryStatesAsync(ServiceRecord service,
            IReadOnlyList<RequestEntryQuery> entries, CancellationToken cancellationToken) =>
            Task.FromResult(RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>.Unavailable("unused"));

        public Task<RequestCallResult<IReadOnlyList<RequestQueueEntry>>> GetQueueAsync(ServiceRecord service, IReadOnlyList<string> entryKeys,
            CancellationToken cancellationToken) =>
            Task.FromResult(RequestCallResult<IReadOnlyList<RequestQueueEntry>>.Ok([]));

        public Task<RequestCallResult<IReadOnlyList<RequestHolding>>> ListHoldingsAsync(ServiceRecord service, CancellationToken cancellationToken) =>
            Task.FromResult(RequestCallResult<IReadOnlyList<RequestHolding>>.Unavailable("unused"));

        public string? HoldingQuality(HoldingQualityInput input) => input.QualityKey switch
        {
            "uhd" => ServiceRules.Uhd,
            "std" => ServiceRules.Standard,
            _ => null,
        };
    }
}
