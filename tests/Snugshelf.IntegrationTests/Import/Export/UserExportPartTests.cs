using System.Net;
using System.Text.Json.Nodes;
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
            s.AddSingleton<IUserExportPart>(new Part("apiKeys", UserExportPartScope.Full));
            s.AddSingleton<IUserExportPart>(new Part("notes", UserExportPartScope.History));
        });
        var user = await h.AddUserAsync("anna", h.LibraryId);

        var history = JsonNode.Parse(await (await h.Host.SendAsync(HttpMethod.Get, "/users/me/export", userId: user)).Content.ReadAsStringAsync(Ct))!.AsObject();
        var full = JsonNode.Parse(await (await h.Host.SendAsync(HttpMethod.Get, "/users/me/export?scope=full", userId: user)).Content.ReadAsStringAsync(Ct))!.AsObject();

        Assert.Empty(history["keeps"]!.AsArray());
        Assert.Equal("notes", history["notes"]![0]!["key"]!.GetValue<string>());
        Assert.False(history.ContainsKey("apiKeys"));
        Assert.Equal("self", full["apiKeys"]![0]!["user"]!.GetValue<string>());
        Assert.True(full.ContainsKey("notes"));
    }

    [Fact]
    public void Reserved_and_duplicate_keys_are_refused()
    {
        Assert.Throws<InvalidOperationException>(() => new UserExporter(null!, null!, TimeProvider.System, [new Part("items", UserExportPartScope.History)]));
        Assert.Throws<InvalidOperationException>(() => new UserExporter(null!, null!, TimeProvider.System,
            [new Part("keeps", UserExportPartScope.History), new Part("Keeps", UserExportPartScope.Full)]));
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
