using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Downloads;
using Snugshelf.Server.Addons.Repositories;
using Snugshelf.Server.Tests.Addons.Packages;
using static Snugshelf.IntegrationTests.Addons.Repositories.TestIndexes;

namespace Snugshelf.IntegrationTests.Addons.Repositories;

/// <summary>
/// Repositories (work package scope items 4, 6, 15; criterion "Repositories and keys"): add with a live index read,
/// keys offered untrusted with fingerprints, refusals, removal clearing update columns and notices, live entries and
/// the package source of one entry. Both providers.
/// </summary>
public sealed class RepositoryServiceTests(PostgresFixture postgres)
{
    private static readonly Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters KeyA = TestPackages.Key(1);
    private static readonly Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters KeyB = TestPackages.Key(2);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Adding_a_repository_returns_its_keys_with_fingerprints_and_trust_and_audits(DatabaseKind kind)
    {
        await using var h = await RepositoryHost.StartAsync(kind, postgres);
        var admin = await h.AddUserAsync();
        Assert.Null((await h.Service<IAddonPublisherKeyService>().TrustAsync(TestPackages.PublicKey(KeyB), "b", admin, null, Ct)).Problem);
        h.Web.Serve(RepositoryHost.IndexUrl, Index("Example addons", [Key("a", KeyA), Key("b", KeyB)], Entry("org.example.books", "1.0.0")));

        var added = await h.Service<IAddonRepositoryService>().AddAsync(RepositoryHost.IndexUrl, admin, null, Ct);

        Assert.Null(added.Problem);
        var value = added.Value!;
        Assert.Equal((RepositoryHost.IndexUrl, "Example addons"), (value.Repository.Url, value.Repository.Name));
        Assert.Equal(
            [
                new AddonIndexKeyView("a", TestPackages.PublicKey(KeyA), TestPackages.TrustedKey(KeyA).Fingerprint, false),
                new AddonIndexKeyView("b", TestPackages.PublicKey(KeyB), TestPackages.TrustedKey(KeyB).Fingerprint, true),
            ],
            value.Keys);
        await using var db = await h.DbAsync();
        var row = await db.AddonRepositories.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((value.Repository.Id, admin, (string?)null), (row.Id, row.CreatedByUserId, row.LastError));
        Assert.Equal(1, await db.AddonPublisherKeys.CountAsync(Ct));
        var audit = Assert.Single(await h.AuditsAsync(SecurityAuditKind.AddonRepositoryAdded));
        var detail = JsonNode.Parse(audit.Detail)!;
        Assert.Equal((admin, row.Id.ToString("D"), RepositoryHost.IndexUrl), (audit.ActorId, (string?)detail["repositoryId"], (string?)detail["url"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Adding_a_url_twice_answers_repository_exists(DatabaseKind kind)
    {
        await using var h = await RepositoryHost.StartAsync(kind, postgres);
        h.Web.Serve(RepositoryHost.IndexUrl, Index("R", []));
        await h.AddRepositoryAsync();

        var again = await h.Service<IAddonRepositoryService>().AddAsync(RepositoryHost.IndexUrl, await h.AddUserAsync(), null, Ct);

        Assert.Equal((409, "addon.repository_exists"), (again.Problem!.Status, again.Problem.Code));
        await using var db = await h.DbAsync();
        Assert.Equal(1, await db.AddonRepositories.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_invalid_index_an_http_url_and_an_unreachable_index_are_refused_without_a_row(DatabaseKind kind)
    {
        await using var h = await RepositoryHost.StartAsync(kind, postgres);
        var admin = await h.AddUserAsync();
        var service = h.Service<IAddonRepositoryService>();
        h.Web.Serve(RepositoryHost.IndexUrl, """{ "name": "R" }"""u8.ToArray());

        var invalid = await service.AddAsync(RepositoryHost.IndexUrl, admin, null, Ct);
        var http = await service.AddAsync("http://repo.example.org/index.json", admin, null, Ct);
        var unreachable = await service.AddAsync("https://repo.example.org/missing.json", admin, null, Ct);

        Assert.Equal((400, "addon.repository_invalid"), (invalid.Problem!.Status, invalid.Problem.Code));
        Assert.Equal((400, "addon.url_not_allowed"), (http.Problem!.Status, http.Problem.Code));
        Assert.Equal((502, "addon.download_failed"), (unreachable.Problem!.Status, unreachable.Problem.Code));
        await using var db = await h.DbAsync();
        Assert.Equal(0, await db.AddonRepositories.CountAsync(Ct));
        Assert.Empty(await h.AuditsAsync(SecurityAuditKind.AddonRepositoryAdded));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Removing_a_repository_clears_the_update_columns_and_notices_pointing_to_it(DatabaseKind kind)
    {
        await using var h = await RepositoryHost.StartAsync(kind, postgres);
        h.Web.Serve(RepositoryHost.IndexUrl, Index("R", [], Entry("org.example.books", "2.0.0")));
        h.Web.Serve(RepositoryHost.SecondIndexUrl, Index("S", [], Entry("org.example.music", "2.0.0", url: "https://second.example.org/m.snugaddon")));
        var removed = await h.AddRepositoryAsync();
        var kept = await h.AddRepositoryAsync(RepositoryHost.SecondIndexUrl);
        await h.AddStateAsync("org.example.books", "1.0.0");
        await h.AddStateAsync("org.example.music", "1.0.0");
        await h.RunUpdateCheckAsync();
        await h.Service<IAdminNotices>().RaiseAsync(AdminNoticeSeverity.Warning, AddonErrors.RepositoryUnreachable, removed.ToString("D"), "x", Ct);
        var admin = await h.AddUserAsync();

        var outcome = await h.Service<IAddonRepositoryService>().RemoveAsync(removed, admin, null, Ct);

        Assert.Equal((true, true), (outcome.Succeeded, outcome.Value));
        var books = await h.StateAsync("org.example.books");
        var music = await h.StateAsync("org.example.music");
        Assert.Equal(((string?)null, (Guid?)null), (books.UpdateVersion, books.UpdateRepositoryId));
        Assert.Equal(("2.0.0", (Guid?)kept), (music.UpdateVersion, music.UpdateRepositoryId));
        Assert.Equal(["org.example.music"], (await h.NoticesAsync(AddonErrors.UpdateAvailable)).Select(n => n.Scope));
        Assert.Empty(await h.NoticesAsync(AddonErrors.RepositoryUnreachable));
        var audit = Assert.Single(await h.AuditsAsync(SecurityAuditKind.AddonRepositoryRemoved));
        Assert.Equal((admin, removed.ToString("D")), (audit.ActorId, (string?)JsonNode.Parse(audit.Detail)!["repositoryId"]));
        Assert.Equal([kept], (await h.Service<IAddonRepositoryService>().ListAsync(Ct)).Select(r => r.Id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Removing_an_unknown_repository_answers_repository_not_found(DatabaseKind kind)
    {
        await using var h = await RepositoryHost.StartAsync(kind, postgres);

        var outcome = await h.Service<IAddonRepositoryService>().RemoveAsync(Guid.NewGuid(), await h.AddUserAsync(), null, Ct);

        Assert.Equal((404, "addon.repository_not_found"), (outcome.Problem!.Status, outcome.Problem.Code));
        Assert.Empty(await h.AuditsAsync(SecurityAuditKind.AddonRepositoryRemoved));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Entries_carry_compatibility_installed_and_pending_version_and_key_trust(DatabaseKind kind)
    {
        await using var h = await RepositoryHost.StartAsync(kind, postgres);
        var admin = await h.AddUserAsync();
        await h.Service<IAddonPublisherKeyService>().TrustAsync(TestPackages.PublicKey(KeyA), null, admin, null, Ct);
        h.Web.Serve(RepositoryHost.IndexUrl, Index("R", [Key("a", KeyA), Key("b", KeyB)],
            Entry("org.example.books", "1.5.0", signatureKey: "a"),
            Entry("org.example.books", "3.0.0", contract: ">=2.0 <3", signatureKey: "b"),
            Entry("org.example.music", "1.0.0", minServerVersion: "999.0.0")));
        var repository = await h.AddRepositoryAsync();
        await h.AddStateAsync("org.example.books", "1.0.0", pending: "1.2.0");

        var entries = await h.Service<IAddonRepositoryService>().EntriesAsync(repository, Ct);

        Assert.Null(entries.Problem);
        var fingerprintA = TestPackages.TrustedKey(KeyA).Fingerprint;
        var fingerprintB = TestPackages.TrustedKey(KeyB).Fingerprint;
        Assert.Equal(
            [
                ("org.example.books", "3.0.0", "b", fingerprintB, false, false, "contract", "1.0.0", "1.2.0"),
                ("org.example.books", "1.5.0", "a", fingerprintA, true, true, null, "1.0.0", "1.2.0"),
                ("org.example.music", "1.0.0", null, null, false, false, "server_version", null, null),
            ],
            entries.Value!.Addons.Select(e => (e.Id, e.Version, e.SignatureKey, e.KeyFingerprint, e.KeyTrusted, e.Compatible, e.IncompatibleReason,
                e.InstalledVersion, e.PendingVersion)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Resolving_an_entry_returns_url_hash_size_and_the_index_host_target(DatabaseKind kind)
    {
        await using var h = await RepositoryHost.StartAsync(kind, postgres);
        h.Web.Serve(RepositoryHost.IndexUrl, Index("R", [], Entry("org.example.books", "1.5.0")));
        var repository = await h.AddRepositoryAsync();
        var service = h.Service<IAddonRepositoryService>();

        var listed = await service.ResolveEntryAsync(repository, "org.example.books", "1.5.0", Ct);
        var unlisted = await service.ResolveEntryAsync(repository, "org.example.books", "9.0.0", Ct);
        var unknown = await service.ResolveEntryAsync(Guid.NewGuid(), "org.example.books", "1.5.0", Ct);

        var source = listed.Value!;
        Assert.Equal((repository, "https://repo.example.org/pkg/org.example.books-1.5.0.snugaddon", new string('a', 64), 1234L),
            (source.RepositoryId, source.Url, source.Sha256, source.Size));
        Assert.Equal((AddonDownloadTargetKind.IndexListed, "repo.example.org"), (source.Target.Kind, source.Target.IndexHost));
        Assert.Equal((404, "addon.not_found", "problems.addon.not_found.repository_entry"), (unlisted.Problem!.Status, unlisted.Problem.Code, unlisted.Problem.Text?.Key));
        Assert.Equal((404, "addon.repository_not_found"), (unknown.Problem!.Status, unknown.Problem.Code));
    }
}
