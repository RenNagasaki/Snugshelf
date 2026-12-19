using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// Addon secrets with the Full fixture (criterion "Secrets"): a value written through the fixture endpoint reads back,
/// is stored encrypted, stays out of store lists, the export and the limit sum, and no other addon can read it.
/// Both providers.
/// </summary>
public sealed class SecretsTests(PostgresFixture postgres)
{
    private const string Full = "org.example.full";

    private const string Value = "s3cr3t-token-value";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Secret(string Value);

    private sealed record Entry(string Key);

    private sealed record Page(IReadOnlyList<Entry> Entries, string? NextAfterKey);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_secret_reads_back_and_is_stored_encrypted(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);

        Assert.Equal(HttpStatusCode.NoContent, (await host.FullAsync(HttpMethod.Put, "secrets/api-token", new { value = Value })).StatusCode);
        var read = await host.ReadAsync<Secret>(await host.FullAsync(HttpMethod.Get, "secrets/api-token"));
        var missing = await host.FullAsync(HttpMethod.Get, "secrets/other");

        await using var context = await host.ContextAsync();
        var raw = await context.AddonData.AsNoTracking().SingleAsync(d => d.AddonId == Full && d.Key == AddonSecretStore.KeyPrefix + "api-token", Ct);
        Assert.Equal(Value, read.Value);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(AddonDataScope.Global, raw.Scope);
        Assert.DoesNotContain(Value, raw.Value, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_secret_is_absent_from_store_lists_the_export_and_the_limit_sum(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full);
        await host.FullAsync(HttpMethod.Put, "secrets/api-token", new { value = Value });
        await host.FullAsync(HttpMethod.Put, "store/global/visible", new { value = 1 });

        var page = await host.ReadAsync<Page>(await host.FullAsync(HttpMethod.Get, "store/global?limit=500"));
        var byKey = await host.FullAsync(HttpMethod.Get, "store/global/%24secret%3Aapi-token");
        var export = await (await host.SendAsync(HttpMethod.Get, "/users/me/export?scope=full")).Content.ReadAsStringAsync(Ct);

        await using var context = await host.ContextAsync();
        var rows = await context.AddonData.AsNoTracking().Where(d => d.AddonId == Full).Select(d => new { d.Key, d.Value }).ToListAsync(Ct);
        var visibleChars = rows.Where(r => !r.Key.StartsWith(AddonStoreService.ReservedKeyPrefix, StringComparison.Ordinal)).Sum(r => (long)r.Value.Length);
        Assert.Contains(page.Entries, e => e.Key == "visible");
        Assert.DoesNotContain(page.Entries, e => e.Key.Contains("secret", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.BadRequest, byKey.StatusCode);
        Assert.NotNull(JsonNode.Parse(export)!["addons"]);
        Assert.DoesNotContain("api-token", export, StringComparison.Ordinal);
        Assert.Contains(rows, r => r.Key == AddonSecretStore.KeyPrefix + "api-token");
        Assert.Equal(visibleChars, await AddonStoreService.TotalCharsAsync(context, Full, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Another_addon_cannot_read_the_secret(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Full, AddonFixture.Old);
        await host.FullAsync(HttpMethod.Put, "secrets/api-token", new { value = Value });
        var store = host.Host.Services.GetRequiredService<AddonSecretStore>();
        var protection = host.Host.Services.GetRequiredService<IDataProtectionProvider>();
        var other = AddonFixture.Old.Id;

        var ownRead = await store.GetAsync(Full, "api-token", AddonSecrets.Cipher(protection, Full), Ct);
        var otherRead = await store.GetAsync(other, "api-token", AddonSecrets.Cipher(protection, other), Ct);
        await using (var context = await host.ContextAsync())
        {
            var raw = await context.AddonData.AsNoTracking().SingleAsync(d => d.AddonId == Full && d.Key == AddonSecretStore.KeyPrefix + "api-token", Ct);
            context.AddonData.Add(AddonData.Create(other, AddonDataScope.Global, raw.Key, raw.Value, raw.UpdatedAt));
            await context.SaveChangesAsync(Ct);
        }

        Assert.Equal((Value, (string?)null), (ownRead, otherRead));
        await Assert.ThrowsAnyAsync<CryptographicException>(() => store.GetAsync(other, "api-token", AddonSecrets.Cipher(protection, other), Ct));
    }
}
