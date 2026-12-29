using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// Start step 8a (plan <c>m8-addon-loader</c> T4, criteria "Load checks" and "State"): every check sets exactly the
/// failing addon to <c>failed</c> with a readable reason and notice <c>addon.load_failed</c>, the server still starts,
/// the other fixture stays loaded and nothing of the failed addon is registered. Both providers.
/// </summary>
public sealed class LoaderTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>One rule of the manifest check: how the installed <c>addon.json</c> of Full is broken, and a part of the reason.</summary>
    public sealed record ManifestCase(string Name, Func<JsonObject, string?> Change, string Reason)
    {
        public override string ToString() => Name;
    }

    private static readonly ManifestCase[] ManifestCases =
    [
        new("no JSON", _ => "{", "is not valid JSON"),
        new("no object", _ => "[]", "is not a JSON object"),
        new("id pattern", m => Set(m, "id", "Org.Example.Full"), "is not a lowercase reverse-DNS id"),
        new("id differs from the row", m => Set(m, "id", "org.example.other"), "differs from the installed addon"),
        new("version differs", m => Set(m, "version", "9.9.9"), "differs from the installed version"),
        new("contract missing", m => Remove(m, "contract"), "contract is missing"),
        new("minServerVersion no version", m => Set(m, "minServerVersion", "soon"), "minServerVersion 'soon' is not a version"),
        new("entry missing", m => Remove(m, "entry"), "entry is missing"),
        new("entry.assembly with a path", m => SetEntry(m, "assembly", "../Snugshelf.Addons.Fixtures.Full.dll"), "is not a plain file name"),
        new("entry.assembly not in the folder", m => SetEntry(m, "assembly", "Missing.dll"), "is not in the addon folder"),
        new("entry.type missing", m => SetEntry(m, "type", null), "entry.type is missing"),
        new("names.en missing", m => { m["names"] = new JsonObject { ["de"] = "Nur Deutsch" }; return null; }, "names.en is missing"),
        new("storeSchemaVersion negative", m => { m["storeSchemaVersion"] = -1; return null; }, "is not an integer of at least 0"),
        new("contributes unknown key", m => { m["contributes"]!["widgets"] = new JsonArray("a"); return null; }, "unknown key 'widgets'"),
        new("contributes no string array", m => { m["contributes"]!["jobs"] = "work"; return null; }, "contributes.jobs is not an array of strings"),
        new("contract range invalid", m => Set(m, "contract", "any"), "contract range 'any' is invalid"),
        new("contract range excludes the server", m => Set(m, "contract", ">=2.0 <3"), "needs contract >=2.0 <3"),
        new("minServerVersion above the server", m => Set(m, "minServerVersion", "99.0.0"), "needs server version 99.0.0"),
        new("license not allowed", m => Set(m, "license", "Proprietary"), "license 'Proprietary' is not on the allowlist"),
        new("license missing", m => Remove(m, "license"), "license '' is not on the allowlist"),
        new("entry type missing in the assembly", m => SetEntry(m, "type", "Snugshelf.Addons.Fixtures.Full.Nope"), "entry type Snugshelf.Addons.Fixtures.Full.Nope is not in"),
        new("contribution not listed", m => { m["contributes"]!["clientEvents"] = new JsonArray(); return null; },
            "'ping' is registered but not listed in contributes.clientEvents"),
    ];

    public static TheoryData<DatabaseKind, ManifestCase> ManifestRules()
    {
        var data = new TheoryData<DatabaseKind, ManifestCase>();
        foreach (var kind in (DatabaseKind[])[DatabaseKind.Postgres, DatabaseKind.Sqlite])
        {
            foreach (var rule in ManifestCases)
                data.Add(kind, rule);
        }
        return data;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_loaded_addon_refreshes_its_display_data_and_serves_its_endpoints(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);

        var state = await AddonFixtures.StateAsync(host.Db, AddonFixture.Full.Id);
        var response = await host.FullAsync(HttpMethod.Get, "admin/ping");

        Assert.Equal((AddonStatus.Loaded, (string?)null), (state.Status, state.Reason));
        Assert.Equal(("Example", "AGPL-3.0-or-later"), (state.Publisher, state.License));
        Assert.Equal(new Dictionary<string, string> { ["en"] = "Full fixture", ["de"] = "Voll-Fixture" },
            JsonSerializer.Deserialize<Dictionary<string, string>>(state.Names!));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(ManifestRules))]
    public async Task Each_manifest_rule_fails_only_that_addon(DatabaseKind kind, ManifestCase rule)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await AddonFixtures.InstallAsync(db, AddonFixture.Old);
        var path = Path.Combine(AddonFixtures.Folder(db, AddonFixture.Full), "addon.json");
        var manifest = JsonNode.Parse(await File.ReadAllTextAsync(path, Ct))!.AsObject();
        await File.WriteAllTextAsync(path, rule.Change(manifest) ?? manifest.ToJsonString(), Ct);

        await using var host = await AddonFixtures.StartAsync(db);

        await AssertFailedAsync(host, AddonFixture.Full, rule.Reason, AddonFixture.Old);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_missing_manifest_fails_the_addon(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await AddonFixtures.InstallAsync(db, AddonFixture.Old);
        File.Delete(Path.Combine(AddonFixtures.Folder(db, AddonFixture.Full), "addon.json"));

        await using var host = await AddonFixtures.StartAsync(db);

        await AssertFailedAsync(host, AddonFixture.Full, "addon.json is missing in the addon folder", AddonFixture.Old);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_first_party_row_from_the_config_folder_is_missing_because_only_the_bundle_ships_first_party_addons(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var reserved = AddonFixture.Full with { Id = "snugshelf.fixture" };
        await AddonFixtures.InstallAsync(db, reserved);
        await AddonFixtures.InstallAsync(db, AddonFixture.Old);
        AddonFixtures.ChangeManifest(db, reserved, m => m["id"] = reserved.Id);

        await using var host = await AddonFixtures.StartAsync(db);

        var state = await AddonFixtures.StateAsync(db, reserved.Id);
        Assert.Equal((AddonStatus.Missing, AddonLoader.NotShippedReason), (state.Status, state.Reason));
        Assert.Empty(await host.NoticesAsync(AddonErrors.LoadFailed));
        Assert.Equal([.. AddonFixtures.FirstPartyIds, AddonFixture.Old.Id], host.Host.Services.GetRequiredService<AddonRegistry>().Addons.Select(a => a.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await host.AddonAsync(HttpMethod.Get, reserved.Id, "info")).StatusCode);
        Assert.True(Directory.Exists(AddonFixtures.Folder(db, reserved)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_higher_stored_store_schema_fails_the_addon_and_keeps_the_version(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full, storeSchemaVersion: 5);
        await AddonFixtures.InstallAsync(db, AddonFixture.Old);

        await using var host = await AddonFixtures.StartAsync(db);

        await AssertFailedAsync(host, AddonFixture.Full, "store schema version 5, this version of the addon supports up to 1", AddonFixture.Old);
        Assert.Equal(5, (await AddonFixtures.StateAsync(db, AddonFixture.Full.Id)).StoreSchemaVersion);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_invalid_setting_value_fails_the_addon(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await AddonFixtures.InstallAsync(db, AddonFixture.Old);

        await using var host = await AddonFixtures.StartAsync(db, null, ("Addons:org.example.full:limit", "500"));

        await AssertFailedAsync(host, AddonFixture.Full, "setting 'limit': '500' is invalid: limit must be between 1 and 100", AddonFixture.Old);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_setting_value_of_the_wrong_type_fails_the_addon(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await AddonFixtures.InstallAsync(db, AddonFixture.Old);

        await using var host = await AddonFixtures.StartAsync(db, null, ("Addons:org.example.full:limit", "many"));

        await AssertFailedAsync(host, AddonFixture.Full, "setting 'limit': 'many' is not a Int32", AddonFixture.Old);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_throwing_Configure_fails_the_addon_and_registers_none_of_its_contributions(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Throws, AddonFixture.Full);

        await AssertFailedAsync(host, AddonFixture.Throws, "Configure threw", AddonFixture.Full);
        Assert.False(host.Host.Services.GetRequiredService<IJobKindCatalog>().IsKnown("org.example.throws:never"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_newer_shared_assembly_reference_names_the_assembly_and_both_versions(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Future, AddonFixture.Full);

        await AssertFailedAsync(host, AddonFixture.Future, "Snugshelf.Addons.Fixtures.Future.dll references Microsoft.Extensions.", AddonFixture.Full);
        var reason = (await AddonFixtures.StateAsync(host.Db, AddonFixture.Future.Id)).Reason!;
        var match = System.Text.RegularExpressions.Regex.Match(reason, @"references (Microsoft\.Extensions\.[A-Za-z.]+) 11\.0\.0\.0, the server has \1 (10\.[0-9.]+)\.$");
        Assert.True(match.Success, reason);
        Assert.Equal(AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == match.Groups[1].Value).GetName().Version!.ToString(),
            match.Groups[2].Value);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_row_without_its_folder_becomes_missing(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.AddStateAsync(db, "org.example.gone", "1.0.0");
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);

        await using var host = await AddonFixtures.StartAsync(db);

        var state = await AddonFixtures.StateAsync(db, "org.example.gone");
        Assert.Equal(AddonStatus.Missing, state.Status);
        Assert.Equal("The folder of version 1.0.0 is not installed.", state.Reason);
        Assert.Equal(AddonStatus.Loaded, (await AddonFixtures.StateAsync(db, AddonFixture.Full.Id)).Status);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_disabled_row_becomes_disabled_and_is_not_loaded(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full, enabled: false);
        await AddonFixtures.InstallAsync(db, AddonFixture.Old);

        await using var host = await AddonFixtures.StartAsync(db);

        Assert.Equal(AddonStatus.Disabled, (await AddonFixtures.StateAsync(db, AddonFixture.Full.Id)).Status);
        Assert.Null(host.Host.Services.GetRequiredService<AddonRegistry>().Find(AddonFixture.Full.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await host.FullAsync(HttpMethod.Get, "admin/ping")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.AddonAsync(HttpMethod.Get, AddonFixture.Old.Id, "info")).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unknown_folder_raises_a_notice_but_packages_and_dot_folders_do_not(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        foreach (var name in new[] { "org.example.stray", "packages", ".staging" })
            Directory.CreateDirectory(Path.Combine(AddonFixtures.AddonsRoot(db), name));

        await using var host = await AddonFixtures.StartAsync(db);

        var notice = Assert.Single(await host.NoticesAsync(AddonErrors.FolderWithoutState));
        Assert.Equal("org.example.stray", notice.Scope);
        Assert.Equal(AddonStatus.Loaded, (await AddonFixtures.StateAsync(db, AddonFixture.Full.Id)).Status);
    }

    /// <summary>
    /// The failed addon: status, reason, one notice scoped to it, none of its contributions in the registry or the
    /// routing; the bundled addon and the other fixture are loaded, the fixture answers.
    /// </summary>
    internal static async Task AssertFailedAsync(ItemHost host, AddonFixture failed, string reason, AddonFixture other)
    {
        var state = await AddonFixtures.StateAsync(host.Db, failed.Id);
        Assert.True(state.Status == AddonStatus.Failed, $"{failed.Id} is {state.Status}\n{host.Host.Messages}");
        Assert.Contains(reason, state.Reason, StringComparison.Ordinal);
        var notice = Assert.Single(await host.NoticesAsync(AddonErrors.LoadFailed));
        Assert.Equal(failed.Id, notice.Scope);
        Assert.Contains(reason, notice.Message, StringComparison.Ordinal);

        var registry = host.Host.Services.GetRequiredService<AddonRegistry>();
        Assert.Null(registry.Find(failed.Id));
        Assert.Equal([.. AddonFixtures.FirstPartyIds, other.Id], registry.Addons.Select(a => a.Id));
        Assert.Equal(AddonStatus.Loaded, (await AddonFixtures.StateAsync(host.Db, other.Id)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await host.AddonAsync(HttpMethod.Get, failed.Id, "info")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.AddonAsync(HttpMethod.Get, failed.Id, "admin/ping")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.AddonAsync(HttpMethod.Get, other.Id, other == AddonFixture.Full ? "admin/ping" : "info")).StatusCode);
    }

    private static string? Set(JsonObject manifest, string name, string value)
    {
        manifest[name] = value;
        return null;
    }

    private static string? Remove(JsonObject manifest, string name)
    {
        manifest.Remove(name);
        return null;
    }

    private static string? SetEntry(JsonObject manifest, string name, string? value)
    {
        var entry = manifest["entry"]!.AsObject();
        if (value is null)
            entry.Remove(name);
        else
            entry[name] = value;
        return null;
    }
}
