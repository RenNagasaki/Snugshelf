using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Integrations.Arr;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Migrations;

/// <summary>
/// The service part of work package criterion 4: old-schema *arr rows with known values, migrated by
/// <c>NeutralCoreTables</c> and served by a host on that database, answer the instance view, the connection test and the
/// webhook as before, and a rename of the Sonarr service changes no ownership (the armed <c>deleteViaArr</c> rule stays
/// armed, the holdings stay).
/// </summary>
public sealed class NeutralCoreTablesServiceViewTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_migrated_sonarr_service_answers_its_view_with_both_targets(DatabaseKind kind)
    {
        using var harness = await NeutralCoreTablesHarness.MigratedAsync(kind, postgres);
        await using var running = await harness.StartHostAsync();

        var view = await running.ReadAsync<ArrInstanceView>(await running.SendAsync(HttpMethod.Get, $"/integrations/arr/{harness.SonarrId}"), HttpStatusCode.OK);

        Assert.Equal((harness.SonarrId, ArrKind.Sonarr, "Sonarr", "http://sonarr.test/base", true, true, NeutralCoreTablesHarness.T0),
            (view.Id, view.Kind, view.Name, view.BaseUrl, view.RemoveEntryAfterDelete, view.HasWebhookSecret, view.CreatedAt));
        Assert.Equal(harness.SonarrMappings, view.PathMappings);
        var targets = view.Targets.OrderBy(t => t.Is4K).ToList();
        Assert.Equal(
            [
                (harness.SonarrStandardTargetId, "Sonarr HD", false, true, 4, "/tv", (int?)9, "/anime", ArrSeriesType.Standard, (bool?)true, true, true, 2L),
                (harness.Sonarr4KTargetId, "Sonarr 4K", true, true, 7, "/media/Kinderfilme & Maerchen", null, null, ArrSeriesType.Daily, false, false, false, 1L),
            ],
            targets.Select(t => (t.Id, t.Name, t.Is4K, t.IsDefault, t.QualityProfileId, t.RootFolderPath, t.AnimeQualityProfileId, t.AnimeRootFolderPath,
                t.SeriesType ?? default, t.SeasonFolders, t.SearchOnAdd, t.TagRequestsWithUser, t.Version)));
        Assert.Equal([1, 2], targets[0].Tags);
        Assert.Equal([5], targets[0].AnimeTags);
        Assert.Empty(targets[1].Tags);
        Assert.All(targets, t => Assert.Equal((harness.SonarrId, ArrKind.Sonarr, (ArrMinimumAvailability?)null), (t.InstanceId, t.Kind, t.MinimumAvailability)));

        var radarr = await running.ReadAsync<ArrInstanceView>(await running.SendAsync(HttpMethod.Get, $"/integrations/arr/{harness.RadarrId}"), HttpStatusCode.OK);
        var radarrTarget = Assert.Single(radarr.Targets);
        Assert.Equal((ArrKind.Radarr, false), (radarr.Kind, radarr.RemoveEntryAfterDelete));
        Assert.Equal(harness.RadarrMappings, radarr.PathMappings);
        Assert.Equal((harness.RadarrTargetId, 6, "/movies", ArrMinimumAvailability.InCinemas, (ArrSeriesType?)null, (bool?)null, 5L),
            (radarrTarget.Id, radarrTarget.QualityProfileId, radarrTarget.RootFolderPath, radarrTarget.MinimumAvailability, radarrTarget.SeriesType,
                radarrTarget.SeasonFolders, radarrTarget.Version));
        Assert.Equal([3], radarrTarget.Tags);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_migrated_api_key_still_decrypts_and_the_seeded_webhook_secret_is_accepted(DatabaseKind kind)
    {
        using var harness = await NeutralCoreTablesHarness.MigratedAsync(kind, postgres);
        await using var running = await harness.StartHostAsync();

        var test = await running.ReadAsync<ArrTestResult>(await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{harness.SonarrId}/test"), HttpStatusCode.OK);
        Assert.True(test.Success, test.Code + " " + test.Message);
        Assert.Equal(("Sonarr", (string?)null), (test.AppName, test.Code));
        Assert.Contains("sonarr.test/base/api/v3/system/status", running.Arr.Requests);

        var payload = ArrFixtures.Read("sonarr-webhook-test.json");
        Assert.Equal(HttpStatusCode.Unauthorized, (await running.HookAsync(harness.SonarrId, "wrong", payload)).StatusCode);
        var hook = await running.HookAsync(harness.SonarrId, NeutralCoreTablesHarness.WebhookSecret, payload);
        Assert.Equal(HttpStatusCode.OK, hook.StatusCode);
        Assert.Equal(0, (await hook.Content.ReadFromJsonAsync<ArrWebhookOutcome>(ArrTestHost.Json, Ct))!.Folders);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Renaming_the_migrated_sonarr_service_keeps_the_armed_rule_armed_and_the_holdings(DatabaseKind kind)
    {
        using var harness = await NeutralCoreTablesHarness.MigratedAsync(kind, postgres);
        await using var running = await harness.StartHostAsync();

        var renamed = await running.ReadAsync<ArrInstanceView>(await running.SendAsync(HttpMethod.Put, $"/integrations/arr/{harness.SonarrId}", new
        {
            name = "Sonarr main",
            baseUrl = "http://sonarr.test/base",
            pathMappings = harness.SonarrMappings.Select(m => new ArrMapping(m.From, m.To)).ToArray(),
            removeEntryAfterDelete = true,
        }), HttpStatusCode.OK);

        Assert.Equal(("Sonarr main", true), (renamed.Name, renamed.RemoveEntryAfterDelete));
        Assert.Equal(harness.SonarrMappings, renamed.PathMappings);
        await using var db = await running.ContextAsync();
        var rule = await db.CleanupRules.AsNoTracking().SingleAsync(r => r.Id == harness.ArmedRuleId, Ct);
        Assert.Equal((false, (string?)null, CleanupAction.DeleteViaManager), (rule.DryRun, rule.DryRunReason, rule.Action));
        Assert.False(await db.AdminNotices.AnyAsync(n => n.Code == CleanupDryRunReasons.ArrChanged, Ct));
        var holdings = await db.ExternalHoldings.AsNoTracking().Where(h => h.ServiceId == harness.SonarrId).Select(h => h.Id).ToListAsync(Ct);
        Assert.Equal(new[] { harness.ShowHoldingId, harness.TvdbOnlyHoldingId }.Order(), holdings.Order());
        var ids = await db.ExternalHoldingCatalogueIds.AsNoTracking().Where(i => holdings.Contains(i.HoldingId)).Select(i => new { i.HoldingId, i.Provider, i.Key })
            .ToListAsync(Ct);
        Assert.Equal(
            new[]
            {
                (harness.ShowHoldingId, TransitionalCatalogue.TmdbProviderId, "1399"), (harness.ShowHoldingId, TransitionalCatalogue.TvdbProviderId, "121361"),
                (harness.TvdbOnlyHoldingId, TransitionalCatalogue.TvdbProviderId, "999"),
            }.Order(),
            ids.Select(i => (i.HoldingId, i.Provider, i.Key)).Order());
    }
}
