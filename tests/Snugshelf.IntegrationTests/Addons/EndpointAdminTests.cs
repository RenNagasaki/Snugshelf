using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Api;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Http;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// The admin API of the addons (plan <c>m8-addon-loader</c> T6, criterion "Endpoints"): <c>GET /addons</c>,
/// <c>PUT /addons/{id}/enabled</c> with audit and effect at the next start, and <c>IAddonAvailability</c>. Both providers.
/// </summary>
public sealed class EndpointAdminTests(PostgresFixture postgres)
{
    private const string MissingId = "org.example.gone";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<ItemHost> StartOnAsync(TestDatabase db, params (string Key, string? Value)[] settings)
    {
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await AddonFixtures.InstallAsync(db, AddonFixture.Old, enabled: false);
        await AddonFixtures.AddStateAsync(db, MissingId, "1.0.0");
        return await AddonFixtures.StartAsync(db, settings: settings);
    }

    private async Task<ItemHost> HostAsync(DatabaseKind kind, params (string Key, string? Value)[] settings) =>
        await StartOnAsync(await TestDatabase.CreateAsync(kind, postgres, Ct), settings);

    private static async Task<AddonListView> ListAsync(ItemHost host) =>
        await host.ReadAsync<AddonListView>(await host.SendAsync(HttpMethod.Get, "/addons"));

    private static Task<HttpResponseMessage> SetEnabledAsync(ItemHost host, string id, object body) =>
        host.SendAsync(HttpMethod.Put, $"/addons/{id}/enabled", body);

    private static async Task<List<SecurityAudit>> AuditsAsync(ItemHost host)
    {
        await using var context = await host.ContextAsync();
        var kinds = new[] { SecurityAuditKind.AddonEnabled, SecurityAuditKind.AddonDisabled };
        return [.. (await context.SecurityAudits.AsNoTracking().ToListAsync(Ct)).Where(a => kinds.Contains(a.Kind)).OrderBy(a => a.At)];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_loaded_addon_lists_only_its_registered_csp_sources_not_extra_manifest_entries(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        AddonFixtures.ChangeManifest(db, AddonFixture.Full, m => m["contributes"]!["csp"]!.AsArray().Add("img-src unchecked.example.org"));
        await using var host = await AddonFixtures.StartAsync(db);

        var full = (await ListAsync(host)).Addons.Single(a => a.Id == AddonFixture.Full.Id);

        Assert.Equal(AddonStatus.Loaded, full.Status);
        Assert.Equal(["img-src images.example.org"], full.CspSources);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_list_shows_every_state_row_with_its_manifest_and_the_restart_flags(DatabaseKind kind)
    {
        await using var host = await HostAsync(kind);

        var list = await ListAsync(host);

        Assert.Equal((true, false), (list.RestartAllowed, list.RestartPending));
        Assert.Equal([AddonFixture.Full.Id, MissingId, AddonFixture.Old.Id, .. AddonFixtures.FirstPartyIds], list.Addons.Select(a => a.Id));
        var full = list.Addons[0];
        Assert.Equal(
            ("1.2.0", AddonStatus.Loaded, (string?)null, true, false, "Example", "AGPL-3.0-or-later", "https://example.org/fixtures/full", ">=1.11 <2"),
            (full.Version, full.Status, full.Reason, full.Enabled, full.RestartPending, full.Publisher, full.License, full.Source, full.Contract));
        Assert.Equal(new Dictionary<string, string> { ["en"] = "Full fixture", ["de"] = "Voll-Fixture" }, full.Names);
        Assert.Equal(["img-src images.example.org"], full.CspSources);
        Assert.Equal(["org.example.full.requests"], full.Meters);
        Assert.Equal(["work"], full.Contributes["jobs"]);
        Assert.Equal(["themes"], full.Contributes["themeSources"]);
        Assert.Equal(34, full.Contributes["endpoints"].Count);
        Assert.Equal(["fullmeta", "fullfiles"], full.Contributes["metadataProviders"]);
        Assert.Equal(["bookshop"], full.Contributes["requestBackends"]);
        Assert.Equal(["vault"], full.Contributes["mediaManagers"]);
        Assert.Equal(["fullimport"], full.Contributes["importSources"]);
        Assert.Equal(["fullfeed"], full.Contributes["feedSources"]);
        Assert.Equal(["audio-player"], full.Engines);

        var old = list.Addons[2];
        Assert.Equal((AddonStatus.Disabled, false, "https://example.org/fixtures/old", ">=1.0 <2"), (old.Status, old.Enabled, old.Source, old.Contract));
        Assert.Equal(["GET info"], old.Contributes["endpoints"]);
        Assert.Empty(old.Meters);

        var missing = list.Addons[1];
        Assert.Equal((AddonStatus.Missing, true, (string?)null, (string?)null), (missing.Status, missing.Enabled, missing.Source, missing.Contract));
        Assert.Contains("1.0.0", missing.Reason, StringComparison.Ordinal);
        Assert.Empty(missing.Contributes);
        Assert.Empty(missing.Names);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_list_and_the_endpoints_are_for_admins_only(DatabaseKind kind)
    {
        await using var host = await HostAsync(kind);
        var user = await host.AddUserAsync();

        var list = await host.SendAsync(HttpMethod.Get, "/addons", userId: user);
        var set = await host.SendAsync(HttpMethod.Put, $"/addons/{AddonFixture.Full.Id}/enabled", new { enabled = false }, user);
        var document = await host.SendAsync(HttpMethod.Get, $"/addons/{AddonFixture.Full.Id}/openapi.json", userId: user);

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (list.StatusCode, set.StatusCode, document.StatusCode));
        Assert.True((await AddonFixtures.StateAsync(host.Db, AddonFixture.Full.Id)).Enabled);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Switching_an_addon_is_audited_marks_a_restart_pending_and_takes_effect_at_the_next_start(DatabaseKind kind)
    {
        var host = await HostAsync(kind);
        try
        {
            var disabled = await host.ReadAsync<AddonView>(await SetEnabledAsync(host, AddonFixture.Full.Id, new { enabled = false }));
            var again = await host.ReadAsync<AddonView>(await SetEnabledAsync(host, AddonFixture.Full.Id, new { enabled = false }));
            var enabledOld = await host.ReadAsync<AddonView>(await SetEnabledAsync(host, AddonFixture.Old.Id, new { enabled = true }));
            var listed = await ListAsync(host);
            var stillServed = await host.FullAsync(HttpMethod.Get, "admin/ping");
            var audits = await AuditsAsync(host);

            Assert.Equal((false, true, AddonStatus.Loaded), (disabled.Enabled, disabled.RestartPending, disabled.Status));
            Assert.Equal((false, true), (again.Enabled, again.RestartPending));
            Assert.Equal((true, true, AddonStatus.Disabled), (enabledOld.Enabled, enabledOld.RestartPending, enabledOld.Status));
            Assert.True(listed.RestartPending);
            Assert.Equal(HttpStatusCode.OK, stillServed.StatusCode);
            Assert.Equal([SecurityAuditKind.AddonDisabled, SecurityAuditKind.AddonEnabled], audits.Select(a => a.Kind));
            Assert.All(audits, a => Assert.Equal(host.AdminId, a.ActorId));
            Assert.Equal([AddonFixture.Full.Id, AddonFixture.Old.Id], audits.Select(a => JsonNode.Parse(a.Detail)!["addonId"]!.GetValue<string>()));

            host = await host.RestartAsync();

            var afterRestart = await ListAsync(host);
            Assert.False(afterRestart.RestartPending);
            Assert.Equal(AddonStatus.Disabled, afterRestart.Addons.Single(a => a.Id == AddonFixture.Full.Id).Status);
            Assert.Equal(AddonStatus.Loaded, afterRestart.Addons.Single(a => a.Id == AddonFixture.Old.Id).Status);
            Assert.Equal(HttpStatusCode.NotFound, (await host.FullAsync(HttpMethod.Get, "admin/ping")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await host.AddonAsync(HttpMethod.Get, AddonFixture.Old.Id, "info")).StatusCode);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Switching_back_before_the_restart_clears_the_pending_flag(DatabaseKind kind)
    {
        await using var host = await HostAsync(kind);

        await host.ReadAsync<AddonView>(await SetEnabledAsync(host, AddonFixture.Full.Id, new { enabled = false }));
        var back = await host.ReadAsync<AddonView>(await SetEnabledAsync(host, AddonFixture.Full.Id, new { enabled = true }));

        Assert.Equal((true, false), (back.Enabled, back.RestartPending));
        Assert.False((await ListAsync(host)).RestartPending);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unknown_id_answers_404_and_a_missing_value_400(DatabaseKind kind)
    {
        await using var host = await HostAsync(kind);

        var unknown = await SetEnabledAsync(host, "org.example.unknown", new { enabled = false });
        var noValue = await SetEnabledAsync(host, AddonFixture.Full.Id, new { });

        Assert.Equal((HttpStatusCode.NotFound, AddonErrors.NotFound), (unknown.StatusCode, await ItemHost.CodeAsync(unknown)));
        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.BadRequest), (noValue.StatusCode, await ItemHost.CodeAsync(noValue)));
        Assert.Empty(await AuditsAsync(host));
        Assert.True((await AddonFixtures.StateAsync(host.Db, AddonFixture.Full.Id)).Enabled);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Availability_lists_only_loaded_addons_that_are_still_enabled(DatabaseKind kind)
    {
        await using var host = await HostAsync(kind);
        var availability = host.Host.Services.GetRequiredService<IAddonAvailability>();

        var endpoints = await availability.ForAsync("endpoints", Ct);
        var hubs = await availability.ForAsync("hubs", Ct);
        var engines = await availability.ForAsync("engines", Ct);
        await host.ReadAsync<AddonView>(await SetEnabledAsync(host, AddonFixture.Full.Id, new { enabled = false }));
        var afterDisable = await availability.ForAsync("endpoints", Ct);

        Assert.Equal([AddonFixture.Full.Id], endpoints);
        Assert.Equal([AddonFixture.Full.Id], hubs);
        Assert.Equal([AddonFixtures.VideoId, AddonFixtures.YouTubeId, AddonFixture.Full.Id], engines);
        Assert.Empty(afterDisable);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_AllowRestart_the_list_says_so(DatabaseKind kind)
    {
        await using var host = await HostAsync(kind, ("Server:AllowRestart", "false"));

        Assert.False((await ListAsync(host)).RestartAllowed);
    }
}
