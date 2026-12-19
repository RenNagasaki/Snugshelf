using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Security;
using Snugshelf.Import;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Import.Sources;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Import.Export;

/// <summary>Datenexport (IMPORT „Datei-Format“, D96, Plan <c>m35-sources</c>) auf beiden Providern.</summary>
public sealed class UserExportTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Fixture(ImportHarness H, Guid UserId, Item Visible, Item Hidden, Item Episode);

    private static async Task<Fixture> SeedAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var h = await SourcesHarness.StartSourcesAsync(kind, postgres);
        var userId = await h.AddUserAsync("anna", h.LibraryId);
        var other = await h.AddUserAsync("other", h.LibraryId);
        var hiddenLibrary = await h.Host.CreateLibraryAsync("Hidden", ItemHost.Movies, h.Host.Folder("hidden"));
        var shows = await h.Host.CreateLibraryAsync("Shows", ItemHost.Shows, h.Host.Folder("shows"));
        var visible = await h.Host.AddItemAsync(h.LibraryId, VideoKinds.Movie, "Visible Movie", file: Path.Combine(h.Folder, "visible.mkv"));
        var hidden = await h.Host.AddItemAsync(hiddenLibrary.Id, VideoKinds.Movie, "Secret Movie");
        var show = await h.Host.AddItemAsync(shows.Id, VideoKinds.Show, "Show");
        var season = await h.Host.AddItemAsync(shows.Id, VideoKinds.Season, "Season 1", parentId: show.Id, index: 1);
        var episode = await h.Host.AddItemAsync(shows.Id, VideoKinds.Episode, "Pilot", parentId: season.Id, index: 2);
        await using (var db = await h.Host.ContextAsync())
        {
            db.UserLibraryAccess.Add(new UserLibraryAccess { UserId = userId, LibraryId = shows.Id });
            db.ExternalIds.Add(new ExternalId { ItemId = visible.Id, Provider = "tmdb", Value = "603" });
            db.ExternalIds.Add(new ExternalId { ItemId = hidden.Id, Provider = "imdb", Value = "tt-secret" });
            db.ExternalIds.Add(new ExternalId { ItemId = show.Id, Provider = "tvdb", Value = "777" });
            (await db.Items.SingleAsync(i => i.Id == episode.Id, Ct)).ParentIndexNumber = 1;
            db.UserItemStates.Add(new UserItemState { UserId = userId, ItemId = visible.Id, Watched = true, WatchedChangedAt = ImportHarness.T0, Rating = 80, PlayCount = 1 });
            db.UserItemStates.Add(new UserItemState { UserId = userId, ItemId = hidden.Id, PositionTicks = 42 });
            db.PlayEvents.Add(new PlayEvent { UserId = userId, ItemId = visible.Id, PlayedAt = ImportHarness.T0, Origin = PlayOrigin.Session });
            db.PlayEvents.Add(new PlayEvent { UserId = userId, ItemId = episode.Id, PlayedAt = ImportHarness.T0, Origin = PlayOrigin.Manual });
            db.PlayEvents.Add(new PlayEvent { UserId = other, ItemId = visible.Id, PlayedAt = ImportHarness.T0, Origin = PlayOrigin.Session });
            db.UserItemStates.Add(new UserItemState { UserId = other, ItemId = visible.Id, Rating = 10 });
            db.Devices.Add(new Device { UserId = userId, Name = "Phone", Platform = "ios", CreatedAt = ImportHarness.T0, LastSeenAt = ImportHarness.T0 });
            db.Devices.Add(new Device { UserId = other, Name = "Other phone", Platform = "android", CreatedAt = ImportHarness.T0, LastSeenAt = ImportHarness.T0 });
            await db.SaveChangesAsync(Ct);
        }
        await h.AddUnmatchedAsync(userId, "u1", parked: 3, firstEvent: 0);
        await h.AddUnmatchedAsync(other, "u2", parked: 1, firstEvent: 10);
        return new Fixture(h, userId, visible, hidden, episode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Own_export_has_items_parked_events_and_hidden_items_only_by_ids(DatabaseKind kind)
    {
        var f = await SeedAsync(kind, postgres);
        await using var _ = f.H;

        var response = await f.H.Host.SendAsync(HttpMethod.Get, "/users/me/export", userId: f.UserId);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        Assert.DoesNotContain("visible.mkv", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret Movie", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Other phone", text, StringComparison.Ordinal);
        Assert.DoesNotContain("u2", text, StringComparison.Ordinal);
        var export = await f.H.Host.ReadAsync<UserExport>(response);

        Assert.Equal(1, export.FormatVersion);
        Assert.Equal("anna", export.User.Name);
        Assert.Null(export.Devices);
        Assert.Equal(4, export.Items.Count);

        var visible = Assert.Single(export.Items, i => i.Title == "Visible Movie");
        Assert.True(visible.Matchable);
        Assert.Equal("603", visible.ExternalIds!["tmdb"]);
        Assert.True(visible.Watched);
        Assert.Equal(80, visible.Rating);
        Assert.Equal(PlayOrigin.Session, Assert.Single(visible.Plays).Origin);

        var hidden = Assert.Single(export.Items, i => i.ExternalIds is { } ids && ids.ContainsKey("imdb"));
        Assert.Null(hidden.Title);
        Assert.False(hidden.Matchable);
        Assert.Equal(42, hidden.PositionTicks);

        var episode = Assert.Single(export.Items, i => i.Kind == VideoKinds.Episode);
        Assert.Equal(1, episode.Season);
        Assert.Equal(2, episode.Episode);
        Assert.Equal("777", episode.Show!["externalIds"]!["tvdb"]!.GetValue<string>());
        Assert.True(episode.Matchable);

        var parked = Assert.Single(export.Items, i => i.SourceExternalIds is not null);
        Assert.False(parked.Matchable);
        Assert.Equal("tt-u1", parked.SourceExternalIds!["imdb"]!.GetValue<string>());
        Assert.Equal(3, parked.Plays.Count);
        Assert.Equal(60, parked.SourceState!.Rating);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Full_export_by_an_admin_has_devices_and_writes_the_audit(DatabaseKind kind)
    {
        var f = await SeedAsync(kind, postgres);
        await using var _ = f.H;

        Assert.Equal(HttpStatusCode.Forbidden, (await f.H.Host.SendAsync(HttpMethod.Get, $"/users/{f.UserId}/export", userId: f.UserId)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await f.H.Host.SendAsync(HttpMethod.Get, $"/users/{Guid.NewGuid()}/export")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await f.H.Host.SendAsync(HttpMethod.Get, "/users/me/export?scope=1", userId: f.UserId)).StatusCode);
        var export = await f.H.Host.ReadAsync<UserExport>(await f.H.Host.SendAsync(HttpMethod.Get, $"/users/{f.UserId}/export?scope=full"));

        var device = Assert.Single(export.Devices!);
        Assert.Equal("Phone", device["name"]!.GetValue<string>());
        Assert.NotNull(export.Sessions);
        Assert.NotNull(export.SecurityAudit);
        await using var db = await f.H.Host.ContextAsync();
        var audit = await db.SecurityAudits.SingleAsync(a => a.Kind == SecurityAuditKind.UserDataExported, Ct);
        Assert.Equal(f.UserId, audit.UserId);
        Assert.Equal(f.H.Host.AdminId, audit.ActorId);
        Assert.Contains("full", audit.Detail, StringComparison.Ordinal);

        // Der eigene Export schreibt kein Audit.
        Assert.Equal(HttpStatusCode.OK, (await f.H.Host.SendAsync(HttpMethod.Get, "/users/me/export?scope=full", userId: f.UserId)).StatusCode);
        Assert.Equal(1, await db.SecurityAudits.CountAsync(a => a.Kind == SecurityAuditKind.UserDataExported, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Source_only_entries_carry_the_import_kind_as_item_kind(DatabaseKind kind)
    {
        var h = await SourcesHarness.StartSourcesAsync(kind, postgres);
        await using var _ = h;
        var userId = await h.AddUserAsync("anna", h.LibraryId);
        await h.AddUnmatchedAsync(userId, "u1", parked: 1, firstEvent: 0);
        var episode = await h.AddUnmatchedAsync(userId, "u2", parked: 2, firstEvent: 10);
        await using (var db = await h.Host.ContextAsync())
        {
            (await db.ImportSourceItems.SingleAsync(s => s.Id == episode.Id, Ct)).Kind = ImportItemKind.Episode;
            await db.SaveChangesAsync(Ct);
        }

        var response = await h.Host.SendAsync(HttpMethod.Get, "/users/me/export", userId: userId);
        var items = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["items"]!.AsArray();

        var kinds = items.ToDictionary(i => i!["sourceExternalIds"]!["imdb"]!.GetValue<string>(), i => i!["kind"]!.GetValue<string>());
        Assert.Equal(new Dictionary<string, string> { ["tt-u1"] = "movie", ["tt-u2"] = "episode" }, kinds);
    }
}
