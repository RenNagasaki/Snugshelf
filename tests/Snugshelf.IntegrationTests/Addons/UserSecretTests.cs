using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// User-scoped addon secrets (contract 1.6.0, work package decision 17, acceptance criterion 5): set, get and delete per
/// user through <see cref="IAddonSecrets"/> of <see cref="UserSecretCaseAddon"/> installed under two ids; users and
/// addons stay apart, the secrets never reach the export or the limit sum, the user deletion removes them and an unknown
/// or meanwhile deleted user gets false without a row. Both providers.
/// </summary>
public sealed class UserSecretTests(PostgresFixture postgres)
{
    private const string A = "org.example.usec-a";
    private const string B = "org.example.usec-b";

    private const string AnnaToken = "anna-token-4711";
    private const string BenToken = "ben-token-0815";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Secret(string Value);

    private static async Task InstallAsync(TestDatabase db, string addonId)
    {
        var folder = AddonFixtures.Folder(db, new AddonFixture(AppContext.BaseDirectory, addonId, "1.0.0"));
        Directory.CreateDirectory(folder);
        File.Copy(typeof(UserSecretTests).Assembly.Location, Path.Combine(folder, "Snugshelf.IntegrationTests.dll"));
        await File.WriteAllTextAsync(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = addonId,
            ["version"] = "1.0.0",
            ["contract"] = ">=1.5 <2",
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = typeof(UserSecretCaseAddon).FullName },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "User secret case" },
            ["contributes"] = new JsonObject
            {
                ["endpoints"] = new JsonArray("GET user-secrets/{userId}/{name}", "PUT user-secrets/{userId}/{name}", "DELETE user-secrets/{userId}/{name}"),
            },
        }.ToJsonString(), Ct);
        await AddonFixtures.AddStateAsync(db, addonId, "1.0.0");
    }

    private async Task<ItemHost> HostAsync(DatabaseKind kind, params string[] addonIds)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        foreach (var addonId in addonIds)
            await InstallAsync(db, addonId);
        return await AddonFixtures.StartAsync(db);
    }

    private static Task<HttpResponseMessage> PutAsync(ItemHost host, string addonId, Guid userId, string name, string value) =>
        host.AddonAsync(HttpMethod.Put, addonId, $"user-secrets/{userId}/{name}", new { value });

    private static async Task<string?> GetAsync(ItemHost host, string addonId, Guid userId, string name)
    {
        var response = await host.AddonAsync(HttpMethod.Get, addonId, $"user-secrets/{userId}/{name}");
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        return (await host.ReadAsync<Secret>(response)).Value;
    }

    private static async Task<List<AddonData>> SecretRowsAsync(ItemHost host)
    {
        await using var context = await host.ContextAsync();
        return await context.AddonData.AsNoTracking().Where(d => d.Key.StartsWith(AddonSecretStore.KeyPrefix)).ToListAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_user_secret_is_set_read_overwritten_and_deleted_per_user_and_stored_encrypted(DatabaseKind kind)
    {
        await using var host = await HostAsync(kind, A);
        var anna = await host.AddUserAsync();
        var ben = await host.AddUserAsync();

        var annaSet = await PutAsync(host, A, anna, "token", "first");
        var annaOverwrite = await PutAsync(host, A, anna, "token", AnnaToken);
        var benSet = await PutAsync(host, A, ben, "token", BenToken);
        var annaRead = await GetAsync(host, A, anna, "token");
        var benRead = await GetAsync(host, A, ben, "token");
        var annaOther = await GetAsync(host, A, anna, "other");
        var rows = await SecretRowsAsync(host);

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent, HttpStatusCode.NoContent), (annaSet.StatusCode, annaOverwrite.StatusCode, benSet.StatusCode));
        Assert.Equal((AnnaToken, BenToken, (string?)null), (annaRead, benRead, annaOther));
        Assert.Equal(
            [(A, AddonDataScope.User, (Guid?)anna, "$secret:token", 1L), (A, AddonDataScope.User, (Guid?)ben, "$secret:token", 0L)],
            rows.Select(r => (r.AddonId, r.Scope, r.UserId, r.Key, r.Version)).OrderBy(r => r.UserId == anna ? 0 : 1));
        Assert.All(rows, r => Assert.DoesNotContain("token-", r.Value, StringComparison.Ordinal));

        var deleted = await host.AddonAsync(HttpMethod.Delete, A, $"user-secrets/{anna}/token");
        var deletedAgain = await host.AddonAsync(HttpMethod.Delete, A, $"user-secrets/{anna}/token");

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NotFound), (deleted.StatusCode, deletedAgain.StatusCode));
        Assert.Equal(((string?)null, BenToken), (await GetAsync(host, A, anna, "token"), await GetAsync(host, A, ben, "token")));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Another_addon_cannot_read_a_user_secret(DatabaseKind kind)
    {
        await using var host = await HostAsync(kind, A, B);
        var anna = await host.AddUserAsync();
        await PutAsync(host, A, anna, "token", AnnaToken);
        var store = host.Host.Services.GetRequiredService<AddonSecretStore>();
        var protection = host.Host.Services.GetRequiredService<IDataProtectionProvider>();

        var otherRead = await GetAsync(host, B, anna, "token");
        await using (var context = await host.ContextAsync())
        {
            var raw = await context.AddonData.AsNoTracking().SingleAsync(d => d.AddonId == A && d.Key == AddonSecretStore.KeyPrefix + "token", Ct);
            context.AddonData.Add(AddonData.Create(B, AddonDataScope.User, raw.Key, raw.Value, raw.UpdatedAt, userId: anna));
            await context.SaveChangesAsync(Ct);
        }

        Assert.Null(otherRead);
        Assert.Equal(AnnaToken, await GetAsync(host, A, anna, "token"));
        await Assert.ThrowsAnyAsync<CryptographicException>(() => store.GetForUserAsync(B, anna, "token", AddonSecrets.Cipher(protection, B), Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task User_secrets_stay_out_of_the_export_and_the_limit_sum_and_go_with_the_user(DatabaseKind kind)
    {
        await using var host = await HostAsync(kind, A);
        var anna = await host.AddUserAsync();
        var ben = await host.AddUserAsync();
        await PutAsync(host, A, anna, "token", AnnaToken);
        await PutAsync(host, A, ben, "token", BenToken);
        var annaCipher = (await SecretRowsAsync(host)).Single(r => r.UserId == anna).Value;

        var export = await host.SendAsync(HttpMethod.Get, "/users/me/export?scope=full", userId: anna);
        var exportText = await export.Content.ReadAsStringAsync(Ct);
        long limitSum;
        await using (var context = await host.ContextAsync())
            limitSum = await AddonStoreService.TotalCharsAsync(context, A, Ct);
        var deleted = await host.SendAsync(HttpMethod.Delete, $"/users/{anna}?purgeHistory=false");
        var left = await SecretRowsAsync(host);

        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        Assert.NotNull(JsonNode.Parse(exportText)!["addons"]);
        Assert.DoesNotContain(AnnaToken, exportText, StringComparison.Ordinal);
        Assert.DoesNotContain(annaCipher.Trim('"'), exportText, StringComparison.Ordinal);
        Assert.DoesNotContain(AddonSecretStore.KeyPrefix, exportText, StringComparison.Ordinal);
        Assert.Equal(0L, limitSum);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal([(A, (Guid?)ben)], left.Select(r => (r.AddonId, r.UserId)));
        Assert.Equal(BenToken, await GetAsync(host, A, ben, "token"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unknown_user_gets_false_and_nothing_is_written(DatabaseKind kind)
    {
        await using var host = await HostAsync(kind, A);
        var unknown = Guid.CreateVersion7();

        var set = await PutAsync(host, A, unknown, "token", AnnaToken);

        Assert.Equal(HttpStatusCode.NotFound, set.StatusCode);
        Assert.Equal(A + ".unknown_user", await ItemHost.CodeAsync(set));
        Assert.Empty(await SecretRowsAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_user_deleted_between_the_check_and_the_insert_gets_false_and_nothing_is_written(DatabaseKind kind)
    {
        await using var host = await HostAsync(kind, A);
        var anna = await host.AddUserAsync();
        var contexts = host.Host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        var protection = host.Host.Services.GetRequiredService<IDataProtectionProvider>();
        var store = new AddonSecretStore(new DeletingBeforeSave(contexts, anna), TimeProvider.System);

        var set = await store.SetForUserAsync(A, anna, "token", AnnaToken, AddonSecrets.Cipher(protection, A), Ct);

        await using var context = await host.ContextAsync();
        Assert.False(set);
        Assert.False(await context.Users.AnyAsync(u => u.Id == anna, Ct));
        Assert.Empty(await SecretRowsAsync(host));
    }

    /// <summary>Deletes the user right before the first save of any of its contexts: the race the store must survive.</summary>
    private sealed class DeletingBeforeSave(IDbContextFactory<SnugshelfDbContext> inner, Guid userId) : IDbContextFactory<SnugshelfDbContext>
    {
        private bool _deleted;

        public SnugshelfDbContext CreateDbContext()
        {
            var db = inner.CreateDbContext();
            db.SavingChanges += (_, _) =>
            {
                if (_deleted)
                    return;
                _deleted = true;
                using var other = inner.CreateDbContext();
                other.Users.Where(u => u.Id == userId).ExecuteDelete();
            };
            return db;
        }
    }
}

/// <summary>
/// Throwaway addon of <see cref="UserSecretTests"/>: admin endpoints <c>user-secrets/{userId}/{name}</c> that call the
/// user members of <see cref="IAddonSecrets"/>; <c>PUT</c> answers 404 <c>unknown_user</c> when the set returns false.
/// </summary>
public sealed class UserSecretCaseAddon : IAddon
{
    private sealed record SecretBody(string Value);

    public void Configure(IAddonBuilder builder)
    {
        builder.MapGet("user-secrets/{userId}/{name}", AddonEndpointPolicy.Admin, AddonRateLimit.Api, GetAsync);
        builder.MapPut("user-secrets/{userId}/{name}", AddonEndpointPolicy.Admin, AddonRateLimit.Api, PutAsync);
        builder.MapDelete("user-secrets/{userId}/{name}", AddonEndpointPolicy.Admin, AddonRateLimit.Api, DeleteAsync);
    }

    private static IAddonSecrets Secrets(AddonRequest request) => request.Services.GetRequiredService<IAddonSecrets>();

    private static Guid UserId(AddonRequest request) => Guid.Parse(request.RouteValues["userId"]);

    private static async Task<AddonResult> GetAsync(AddonRequest request)
    {
        var value = await Secrets(request).GetForUserAsync(UserId(request), request.RouteValues["name"], request.RequestAborted);
        return value is null ? AddonResult.Problem("not_found", 404) : AddonResult.Json(new SecretBody(value));
    }

    private static async Task<AddonResult> PutAsync(AddonRequest request)
    {
        var body = await request.ReadJsonAsync<SecretBody>();
        if (body is null)
            return AddonResult.Problem("invalid_request", 400);
        return await Secrets(request).SetForUserAsync(UserId(request), request.RouteValues["name"], body.Value, request.RequestAborted)
            ? AddonResult.NoContent()
            : AddonResult.Problem("unknown_user", 404);
    }

    private static async Task<AddonResult> DeleteAsync(AddonRequest request) =>
        await Secrets(request).DeleteForUserAsync(UserId(request), request.RouteValues["name"], request.RequestAborted)
            ? AddonResult.NoContent()
            : AddonResult.Problem("not_found", 404);
}
