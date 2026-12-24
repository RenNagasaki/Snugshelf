using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Repositories;
using Snugshelf.Server.Tests.Addons.Packages;

namespace Snugshelf.IntegrationTests.Addons.Repositories;

/// <summary>Trusted publisher keys (criterion "Repositories and keys"): trust, untrust, refusals and audits. Both providers.</summary>
public sealed class PublisherKeyServiceTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Trusting_a_key_stores_its_fingerprint_and_audits(DatabaseKind kind)
    {
        await using var h = await RepositoryHost.StartAsync(kind, postgres);
        var admin = await h.AddUserAsync();
        var key = TestPackages.Key(7);

        var trusted = await h.Service<IAddonPublisherKeyService>().TrustAsync(TestPackages.PublicKey(key), "  Example 2026 ", admin, null, Ct);

        var fingerprint = TestPackages.TrustedKey(key).Fingerprint;
        Assert.Equal(((AddonProblem?)null, fingerprint, "Example 2026", (Guid?)admin), (trusted.Problem, trusted.Value!.Fingerprint, trusted.Value.Name, trusted.Value.TrustedByUserId));
        Assert.Equal([fingerprint], (await h.Service<IAddonPublisherKeyService>().ListAsync(Ct)).Select(k => k.Fingerprint));
        var audit = Assert.Single(await h.AuditsAsync(SecurityAuditKind.AddonPublisherTrusted));
        Assert.Equal((admin, fingerprint), (audit.ActorId, (string?)JsonNode.Parse(audit.Detail)!["fingerprint"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_key_trusted_twice_an_invalid_key_and_a_long_name_are_refused(DatabaseKind kind)
    {
        await using var h = await RepositoryHost.StartAsync(kind, postgres);
        var admin = await h.AddUserAsync();
        var service = h.Service<IAddonPublisherKeyService>();
        var key = TestPackages.PublicKey(TestPackages.Key(7));
        await service.TrustAsync(key, null, admin, null, Ct);

        var twice = await service.TrustAsync(key, null, admin, null, Ct);
        var invalid = await service.TrustAsync("MCowBQYDK2VwAyEA", null, admin, null, Ct);
        var longName = await service.TrustAsync(TestPackages.PublicKey(TestPackages.Key(8)), new string('n', 201), admin, null, Ct);

        Assert.Equal((409, "addon.key_exists"), (twice.Problem!.Status, twice.Problem.Code));
        Assert.Equal((400, "addon.key_invalid"), (invalid.Problem!.Status, invalid.Problem.Code));
        Assert.Equal((400, "addon.key_invalid", "problems.addon.key_invalid.name"), (longName.Problem!.Status, longName.Problem.Code, longName.Problem.Text?.Key));
        await using var db = await h.DbAsync();
        Assert.Equal(1, await db.AddonPublisherKeys.CountAsync(Ct));
        Assert.Single(await h.AuditsAsync(SecurityAuditKind.AddonPublisherTrusted));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Untrusting_removes_the_key_by_fingerprint_in_any_case_and_audits(DatabaseKind kind)
    {
        await using var h = await RepositoryHost.StartAsync(kind, postgres);
        var admin = await h.AddUserAsync();
        var service = h.Service<IAddonPublisherKeyService>();
        var fingerprint = (await service.TrustAsync(TestPackages.PublicKey(TestPackages.Key(7)), null, admin, null, Ct)).Value!.Fingerprint;
        await service.TrustAsync(TestPackages.PublicKey(TestPackages.Key(8)), null, admin, null, Ct);

        var removed = await service.UntrustAsync(fingerprint.ToUpperInvariant(), admin, null, Ct);
        var again = await service.UntrustAsync(fingerprint, admin, null, Ct);

        Assert.Equal((true, true), (removed.Succeeded, removed.Value));
        Assert.Equal((404, "addon.key_not_found"), (again.Problem!.Status, again.Problem.Code));
        Assert.Equal([TestPackages.TrustedKey(TestPackages.Key(8)).Fingerprint], (await service.ListAsync(Ct)).Select(k => k.Fingerprint));
        var audit = Assert.Single(await h.AuditsAsync(SecurityAuditKind.AddonPublisherUntrusted));
        Assert.Equal((admin, fingerprint), (audit.ActorId, (string?)JsonNode.Parse(audit.Detail)!["fingerprint"]));
    }
}
