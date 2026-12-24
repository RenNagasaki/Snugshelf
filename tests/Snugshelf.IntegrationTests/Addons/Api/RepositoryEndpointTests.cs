using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Tests.Addons.Packages;
using static Snugshelf.IntegrationTests.Addons.Api.RepositoryApiHost;
using static Snugshelf.IntegrationTests.Addons.Repositories.TestIndexes;

namespace Snugshelf.IntegrationTests.Addons.Api;

/// <summary>
/// The repository and key endpoints of work package scope item 15 (plan task T8b): every endpoint's answer and refusals,
/// the password rule of trusting a key, the audit entries and the admin policy. Both providers.
/// </summary>
public sealed class RepositoryEndpointTests(PostgresFixture postgres)
{
    private static readonly Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters KeyA = TestPackages.Key(1);
    private static readonly Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters KeyB = TestPackages.Key(2);

    private static string FingerprintOf(Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters key) => TestPackages.TrustedKey(key).Fingerprint;

    private static object Trust(Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters key, string? password = Password, string? name = "Example") =>
        new { publicKey = TestPackages.PublicKey(key), name, password };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Adding_a_repository_answers_201_with_its_keys_untrusted_lists_it_and_audits(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        h.Web.Serve(IndexUrl, Index("Example addons", [Key("a", KeyA)], Entry("org.example.books", "1.0.0")));

        using var response = await h.PostAsync("/repositories", new { url = IndexUrl });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonAsync(response);
        var repository = body.GetProperty("repository");
        var id = repository.GetProperty("id").GetGuid();
        Assert.Equal((IndexUrl, "Example addons"), (repository.GetProperty("url").GetString(), repository.GetProperty("name").GetString()));
        var key = Assert.Single(body.GetProperty("keys").EnumerateArray());
        Assert.Equal(("a", FingerprintOf(KeyA), false),
            (key.GetProperty("id").GetString(), key.GetProperty("fingerprint").GetString(), key.GetProperty("trusted").GetBoolean()));
        Assert.Equal($"addons/repositories/{id:D}", response.Headers.Location?.OriginalString);

        using var list = await h.GetAsync("/repositories");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var listed = Assert.Single((await JsonAsync(list)).EnumerateArray());
        Assert.Equal((id, IndexUrl), (listed.GetProperty("id").GetGuid(), listed.GetProperty("url").GetString()));
        var audit = Assert.Single(await h.AuditsAsync(SecurityAuditKind.AddonRepositoryAdded));
        Assert.Equal((h.Root.Id, id.ToString("D")), (audit.ActorId, (string?)JsonNode.Parse(audit.Detail)!["repositoryId"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Adding_refuses_an_http_url_an_invalid_index_an_unreachable_index_and_a_duplicate(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);

        Assert.Equal((HttpStatusCode.BadRequest, "addon.url_not_allowed"),
            await ProblemAsync(await h.PostAsync("/repositories", new { url = "http://repo.example.org/index.json" })));
        Assert.Equal((HttpStatusCode.BadRequest, "addon.url_not_allowed"), await ProblemAsync(await h.PostAsync("/repositories", new { })));
        Assert.Equal((HttpStatusCode.BadGateway, "addon.download_failed"), await ProblemAsync(await h.PostAsync("/repositories", new { url = IndexUrl })));
        h.Web.Serve(IndexUrl, """{ "name": "R" }"""u8.ToArray());
        Assert.Equal((HttpStatusCode.BadRequest, "addon.repository_invalid"), await ProblemAsync(await h.PostAsync("/repositories", new { url = IndexUrl })));
        Assert.Equal((0, 0), await h.RowCountsAsync());

        h.Web.Serve(IndexUrl, Index("R", []));
        await h.AddRepositoryAsync();
        Assert.Equal((HttpStatusCode.Conflict, "addon.repository_exists"), await ProblemAsync(await h.PostAsync("/repositories", new { url = IndexUrl })));
        Assert.Equal((1, 0), await h.RowCountsAsync());
        Assert.Single(await h.AuditsAsync(SecurityAuditKind.AddonRepositoryAdded));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Removing_a_repository_answers_204_audits_and_a_second_time_404(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        h.Web.Serve(IndexUrl, Index("R", []));
        var id = await h.AddRepositoryAsync();

        using var response = await h.DeleteAsync($"/repositories/{id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal((0, 0), await h.RowCountsAsync());
        var audit = Assert.Single(await h.AuditsAsync(SecurityAuditKind.AddonRepositoryRemoved));
        Assert.Equal((h.Root.Id, id.ToString("D")), (audit.ActorId, (string?)JsonNode.Parse(audit.Detail)!["repositoryId"]));
        Assert.Equal((HttpStatusCode.NotFound, "addon.repository_not_found"), await ProblemAsync(await h.DeleteAsync($"/repositories/{id}")));
        Assert.Single(await h.AuditsAsync(SecurityAuditKind.AddonRepositoryRemoved));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_entries_of_a_repository_carry_compatibility_and_key_trust_and_an_unknown_id_answers_404(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        h.Web.Serve(IndexUrl, Index("R", [Key("a", KeyA)],
            Entry("org.example.books", "1.0.0", signatureKey: "a"),
            Entry("org.example.books", "2.0.0", contract: ">=2.0 <3")));
        var id = await h.AddRepositoryAsync();
        Assert.Equal(HttpStatusCode.Created, (await h.PostAsync("/keys", Trust(KeyA))).StatusCode);

        using var response = await h.GetAsync($"/repositories/{id}/addons");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal(id, body.GetProperty("repository").GetProperty("id").GetGuid());
        var entries = body.GetProperty("addons").EnumerateArray()
            .Select(e => (
                e.GetProperty("version").GetString(),
                e.GetProperty("compatible").GetBoolean(),
                e.GetProperty("incompatibleReason").ValueKind == JsonValueKind.Null ? null : e.GetProperty("incompatibleReason").GetString(),
                e.GetProperty("keyFingerprint").ValueKind == JsonValueKind.Null ? null : e.GetProperty("keyFingerprint").GetString(),
                e.GetProperty("keyTrusted").GetBoolean()))
            .ToList();
        Assert.Equal([("2.0.0", false, "contract", null, false), ("1.0.0", true, null, FingerprintOf(KeyA), true)], entries);
        Assert.True(Assert.Single(body.GetProperty("keys").EnumerateArray()).GetProperty("trusted").GetBoolean());

        Assert.Equal((HttpStatusCode.NotFound, "addon.repository_not_found"), await ProblemAsync(await h.GetAsync($"/repositories/{Guid.NewGuid()}/addons")));
        h.Web.Status(IndexUrl, HttpStatusCode.ServiceUnavailable);
        Assert.Equal((HttpStatusCode.BadGateway, "addon.download_failed"), await ProblemAsync(await h.GetAsync($"/repositories/{id}/addons")));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Trusting_a_key_with_the_password_answers_201_lists_it_and_audits(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        using var empty = await h.GetAsync("/keys");
        Assert.Equal(0, (await JsonAsync(empty)).GetArrayLength());

        using var response = await h.PostAsync("/keys", Trust(KeyA));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal((FingerprintOf(KeyA), TestPackages.PublicKey(KeyA), "Example", h.Root.Id),
            (body.GetProperty("fingerprint").GetString(), body.GetProperty("publicKey").GetString(), body.GetProperty("name").GetString(),
                body.GetProperty("trustedByUserId").GetGuid()));
        using var list = await h.GetAsync("/keys");
        var listed = Assert.Single((await JsonAsync(list)).EnumerateArray());
        Assert.Equal(FingerprintOf(KeyA), listed.GetProperty("fingerprint").GetString());
        var audit = Assert.Single(await h.AuditsAsync(SecurityAuditKind.AddonPublisherTrusted));
        Assert.Equal((h.Root.Id, FingerprintOf(KeyA)), (audit.ActorId, (string?)JsonNode.Parse(audit.Detail)!["fingerprint"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Trusting_without_password_answers_400_with_its_text_and_a_wrong_one_403_then_429(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);

        using var missing = await h.PostAsync("/keys", Trust(KeyA, password: null));
        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.BadRequest), await ProblemAsync(missing));
        Assert.Equal("Your password is missing for this addon action. Enter it and try again.",
            (await JsonAsync(missing)).GetProperty("detail").GetString());
        for (var i = 0; i <= FailedAttemptThrottle.FreeAttempts; i++)
            Assert.Equal((HttpStatusCode.Forbidden, ProblemCodes.InvalidCredentials), await ProblemAsync(await h.PostAsync("/keys", Trust(KeyA, "wrong horse"))));

        using var throttled = await h.PostAsync("/keys", Trust(KeyA));

        Assert.Equal((HttpStatusCode.TooManyRequests, ProblemCodes.TooManyAttempts), await ProblemAsync(throttled));
        Assert.Equal("1", throttled.Headers.RetryAfter?.ToString());
        Assert.Equal((0, 0), await h.RowCountsAsync());
        Assert.Empty(await h.AuditsAsync(SecurityAuditKind.AddonPublisherTrusted));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Trusting_refuses_an_invalid_key_a_long_name_and_a_trusted_key(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);

        Assert.Equal((HttpStatusCode.BadRequest, "addon.key_invalid"),
            await ProblemAsync(await h.PostAsync("/keys", new { publicKey = "bm90IGEga2V5", name = "x", password = Password })));
        Assert.Equal((HttpStatusCode.BadRequest, "addon.key_invalid"), await ProblemAsync(await h.PostAsync("/keys", Trust(KeyA, name: new string('n', 201)))));
        Assert.Equal(HttpStatusCode.Created, (await h.PostAsync("/keys", Trust(KeyA))).StatusCode);
        Assert.Equal((HttpStatusCode.Conflict, "addon.key_exists"), await ProblemAsync(await h.PostAsync("/keys", Trust(KeyA, name: "again"))));

        Assert.Equal((0, 1), await h.RowCountsAsync());
        Assert.Single(await h.AuditsAsync(SecurityAuditKind.AddonPublisherTrusted));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Untrusting_a_key_answers_204_audits_and_an_unknown_fingerprint_404(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        Assert.Equal(HttpStatusCode.Created, (await h.PostAsync("/keys", Trust(KeyA))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await h.PostAsync("/keys", Trust(KeyB, name: "B"))).StatusCode);

        using var response = await h.DeleteAsync($"/keys/{FingerprintOf(KeyA).ToUpperInvariant()}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using var list = await h.GetAsync("/keys");
        Assert.Equal([FingerprintOf(KeyB)], (await JsonAsync(list)).EnumerateArray().Select(k => k.GetProperty("fingerprint").GetString()).ToList());
        var audit = Assert.Single(await h.AuditsAsync(SecurityAuditKind.AddonPublisherUntrusted));
        Assert.Equal((h.Root.Id, FingerprintOf(KeyA), "Example"),
            (audit.ActorId, (string?)JsonNode.Parse(audit.Detail)!["fingerprint"], (string?)JsonNode.Parse(audit.Detail)!["name"]));
        Assert.Equal((HttpStatusCode.NotFound, "addon.key_not_found"), await ProblemAsync(await h.DeleteAsync($"/keys/{FingerprintOf(KeyA)}")));
        Assert.Equal((HttpStatusCode.NotFound, "addon.key_not_found"), await ProblemAsync(await h.DeleteAsync("/keys/abc")));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_user_is_refused_by_the_admin_policy_on_every_endpoint(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        h.Web.Serve(IndexUrl, Index("R", []));
        var id = await h.AddRepositoryAsync();
        Assert.Equal(HttpStatusCode.Created, (await h.PostAsync("/keys", Trust(KeyA))).StatusCode);

        var statuses = new[]
        {
            (await h.GetAsync("/repositories", h.UserToken)).StatusCode,
            (await h.PostAsync("/repositories", new { url = "https://repo.example.org/other.json" }, h.UserToken)).StatusCode,
            (await h.DeleteAsync($"/repositories/{id}", h.UserToken)).StatusCode,
            (await h.GetAsync($"/repositories/{id}/addons", h.UserToken)).StatusCode,
            (await h.GetAsync("/keys", h.UserToken)).StatusCode,
            (await h.PostAsync("/keys", Trust(KeyB), h.UserToken)).StatusCode,
            (await h.DeleteAsync($"/keys/{FingerprintOf(KeyA)}", h.UserToken)).StatusCode,
        };

        Assert.All(statuses, s => Assert.Equal(HttpStatusCode.Forbidden, s));
        Assert.Equal((1, 1), await h.RowCountsAsync());
        Assert.Empty(await h.AuditsAsync(SecurityAuditKind.AddonRepositoryRemoved));
        Assert.Empty(await h.AuditsAsync(SecurityAuditKind.AddonPublisherUntrusted));
    }
}
