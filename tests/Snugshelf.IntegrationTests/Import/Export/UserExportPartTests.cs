using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.Export;
using Snugshelf.Import;
using Snugshelf.Import.Export;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Import.Sources;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Import.Export;

/// <summary>Erweiterungspunkt <see cref="IUserExportPart"/> und geparkte Events ohne Quell-Item im Export (D101).</summary>
public sealed class UserExportPartTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Part(string key, UserExportPartScope scope) : IUserExportPart
    {
        public string Key => key;

        public UserExportPartScope Scope => scope;

        public Task<JsonNode> ExportAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<JsonNode>(new JsonArray(new JsonObject { ["user"] = userId == Guid.Empty ? "none" : "self", ["key"] = key }));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Parts_appear_by_scope_and_keeps_defaults_to_an_empty_list(DatabaseKind kind)
    {
        await using var h = await ImportHarness.StartAsync(kind, postgres, s =>
        {
            s.AddSingleton<IUserExportPart>(new Part("extras", UserExportPartScope.Full));
            s.AddSingleton<IUserExportPart>(new Part("notes", UserExportPartScope.History));
        });
        var user = await h.AddUserAsync("anna", h.LibraryId);

        var history = JsonNode.Parse(await (await h.Host.SendAsync(HttpMethod.Get, "/users/me/export", userId: user)).Content.ReadAsStringAsync(Ct))!.AsObject();
        var full = JsonNode.Parse(await (await h.Host.SendAsync(HttpMethod.Get, "/users/me/export?scope=full", userId: user)).Content.ReadAsStringAsync(Ct))!.AsObject();

        Assert.Empty(history["keeps"]!.AsArray());
        Assert.Equal("notes", history["notes"]![0]!["key"]!.GetValue<string>());
        Assert.False(history.ContainsKey("extras"));
        Assert.Equal("self", full["extras"]![0]!["user"]!.GetValue<string>());
        Assert.True(full.ContainsKey("notes"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Api_keys_are_in_the_full_export_without_hash_with_validity_and_deletion(DatabaseKind kind)
    {
        await using var h = await ImportHarness.StartAsync(kind, postgres);
        var user = await h.AddUserAsync("anna", h.LibraryId);
        var t0 = ImportHarness.T0;
        var lastSeen = t0.AddHours(5);
        var liveDevice = new Device { UserId = user, Name = "IPTV", Platform = "api-key", CreatedAt = t0, LastSeenAt = lastSeen };
        var goneDevice = new Device { UserId = user, Name = "Old", Platform = "api-key", CreatedAt = t0, LastSeenAt = t0, AccessRevokedAt = t0.AddDays(1) };
        var deletedAt = t0.AddDays(1);
        await using (var db = await h.Host.ContextAsync())
        {
            var generation = await db.Users.Where(u => u.Id == user).Select(u => u.TokenGeneration).SingleAsync(Ct);
            db.Devices.AddRange(liveDevice, goneDevice);
            db.ApiKeys.Add(new ApiKey { UserId = user, DeviceId = liveDevice.Id, Name = "IPTV", Hash = new string('a', 64), UserTokenGeneration = generation, CreatedAt = t0 });
            db.ApiKeys.Add(new ApiKey
            {
                UserId = user, DeviceId = goneDevice.Id, Name = "Old", Hash = new string('b', 64), UserTokenGeneration = generation,
                CreatedAt = t0.AddMinutes(1), DeletedAt = deletedAt,
            });
            await db.SaveChangesAsync(Ct);
        }

        var before = await ApiKeysAsync(h, user);
        await using (var db = await h.Host.ContextAsync())
            await db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(u => u.SetProperty(x => x.TokenGeneration, x => x.TokenGeneration + 1), Ct);
        var after = await ApiKeysAsync(h, user);
        var history = JsonNode.Parse(await (await h.Host.SendAsync(HttpMethod.Get, "/users/me/export", userId: user)).Content.ReadAsStringAsync(Ct))!.AsObject();

        Assert.False(history.ContainsKey("apiKeys"));
        Assert.Equal(2, before.Count);
        var live = before[0]!.AsObject();
        Assert.Equal(["name", "createdAt", "lastUsedAt", "valid", "deletedAt"], live.Select(property => property.Key));
        Assert.Equal(("IPTV", true), (live["name"]!.GetValue<string>(), live["valid"]!.GetValue<bool>()));
        Assert.Equal(lastSeen, DateTimeOffset.Parse(live["lastUsedAt"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Null(live["deletedAt"]);
        var gone = before[1]!.AsObject();
        Assert.Equal(("Old", false), (gone["name"]!.GetValue<string>(), gone["valid"]!.GetValue<bool>()));
        Assert.Equal(deletedAt, DateTimeOffset.Parse(gone["deletedAt"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal([false, false], after.Select(k => k!["valid"]!.GetValue<bool>()));
        Assert.DoesNotContain(new string('a', 64), after.ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Own_blocks_are_in_the_full_export_with_the_other_users_id_only(DatabaseKind kind)
    {
        await using var h = await ImportHarness.StartAsync(kind, postgres);
        var anna = await h.AddUserAsync("anna", h.LibraryId);
        var ben = await h.AddUserAsync("ben", h.LibraryId);
        var carl = await h.AddUserAsync("carl", h.LibraryId);
        var t0 = ImportHarness.T0;
        await using (var db = await h.Host.ContextAsync())
        {
            db.UserBlocks.AddRange(
                new UserBlock { BlockerUserId = anna, BlockedUserId = carl, CreatedAt = t0.AddHours(2) },
                new UserBlock { BlockerUserId = anna, BlockedUserId = ben, CreatedAt = t0 },
                new UserBlock { BlockerUserId = ben, BlockedUserId = anna, CreatedAt = t0.AddHours(1) });
            await db.SaveChangesAsync(Ct);
        }

        using var response = await h.Host.SendAsync(HttpMethod.Get, "/users/me/export?scope=full", userId: anna);
        var text = await response.Content.ReadAsStringAsync(Ct);
        var history = JsonNode.Parse(await (await h.Host.SendAsync(HttpMethod.Get, "/users/me/export", userId: anna)).Content.ReadAsStringAsync(Ct))!.AsObject();

        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        var blocks = JsonNode.Parse(text)!["blocks"]!.AsArray();
        Assert.All(blocks, b => Assert.Equal(["otherUserId", "createdAt"], b!.AsObject().Select(property => property.Key)));
        Assert.Equal([ben, carl], blocks.Select(b => b!["otherUserId"]!.GetValue<Guid>()));
        Assert.Equal([t0, t0.AddHours(2)], blocks.Select(b => DateTimeOffset.Parse(b!["createdAt"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture)));
        Assert.False(history.ContainsKey("blocks"));
        Assert.DoesNotContain("\"carl\"", blocks.ToJsonString(), StringComparison.Ordinal);
    }

    private static async Task<JsonArray> ApiKeysAsync(ImportHarness h, Guid user)
    {
        using var response = await h.Host.SendAsync(HttpMethod.Get, "/users/me/export?scope=full", userId: user);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        return JsonNode.Parse(text)!["apiKeys"]!.AsArray();
    }

    [Fact]
    public void Reserved_and_duplicate_keys_are_refused()
    {
        Assert.Throws<InvalidOperationException>(() => new UserExporter(null!, null!, TimeProvider.System, [new Part("items", UserExportPartScope.History)], null!));
        Assert.Throws<InvalidOperationException>(() => new UserExporter(null!, null!, TimeProvider.System,
            [new Part("keeps", UserExportPartScope.History), new Part("Keeps", UserExportPartScope.Full)], null!));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Parked_events_without_source_item_are_exported_without_kind(DatabaseKind kind)
    {
        await using var h = await SourcesHarness.StartSourcesAsync(kind, postgres);
        var user = await h.AddUserAsync("anna", h.LibraryId);
        await using (var db = await h.Host.ContextAsync())
        {
            db.PlayEvents.Add(h.ImportEvent(user, null, "gone-key", 1));
            db.PlayEvents.Add(h.ImportEvent(user, null, "gone-key", 2));
            await db.SaveChangesAsync(Ct);
        }

        var response = await h.Host.SendAsync(HttpMethod.Get, "/users/me/export", userId: user);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        Assert.DoesNotContain("gone-key", text, StringComparison.Ordinal);
        var export = await h.Host.ReadAsync<UserExport>(response);

        var orphan = Assert.Single(export.Items);
        Assert.Null(orphan.Kind);
        Assert.False(orphan.Matchable);
        Assert.Equal(2, orphan.Plays.Count);
        Assert.All(orphan.Plays, p => Assert.Equal(PlayOrigin.Import, p.Origin));
    }
}
