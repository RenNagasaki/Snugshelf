using System.Net;
using System.Net.Http.Json;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.Server.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Playback.Progress;

/// <summary><c>GET /users/me/history</c> (Plan <c>m3-progress</c>, Vertrag in <c>HistoryEndpoints</c>), beide Provider.</summary>
public sealed class HistoryTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Card(Guid Id);

    private sealed record Entry(Guid EventId, DateTimeOffset PlayedAt, PlayOrigin Origin, Card Item);

    private sealed record Page(List<Entry> Items, string? NextCursor);

    private static async Task<HttpResponseMessage> GetAsync(AuthHost host, AuthTokens tokens, string query) =>
        await host.SendAsync(HttpMethod.Get, "/api/v1/users/me/history" + query, tokens.AccessToken, Ct);

    private static async Task<Page> PageAsync(AuthHost host, AuthTokens tokens, string query)
    {
        using var response = await GetAsync(host, tokens, query);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<Page>(PlaybackHarness.Json, Ct))!;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task History_pages_newest_first_over_visible_items_only(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var movie = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var show = await PlaybackHarness.AddShowAsync(host, admin, [3], Ct);
        var (userId, user) = await PlaybackHarness.AddUserAsync(host, admin, "viewer", [show.LibraryId], Ct);
        var adminId = await ProgressKit.UserIdAsync(host, PlaybackHarness.AdminName, Ct);
        var t0 = new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
        var visible = new List<PlayEvent>();
        var manual = new List<PlayEvent>();
        await using (var db = await host.DbAsync(Ct))
        {
            // Import-Events brauchen seit M3.5 eine Quelle und beide Schlüssel (CHECK CK_PlayEvent_ImportKeys).
            var source = new ImportSource { Type = "plex", Name = "Plex", SourceInstanceKey = "history-test", CreatedAt = t0 };
            db.ImportSources.Add(source);
            for (var i = 0; i < 6; i++)
            {
                var episode = show.Episodes[i % 3].ItemId;
                var played = new PlayEvent { UserId = userId, ItemId = episode, PlayedAt = t0.AddHours(i * 2), Origin = i % 2 == 0 ? PlayOrigin.Session : PlayOrigin.Import };
                if (played.Origin == PlayOrigin.Import)
                {
                    played.ImportSourceId = source.Id;
                    played.SourceKey = $"{i}:{played.PlayedAt.ToUnixTimeSeconds()}";
                    played.SourceItemKey = $"rk:{i % 3}";
                }
                visible.Add(played);
                // Dazwischen Events des Users auf dem unsichtbaren Film: sie dürfen keine Seite verkürzen.
                db.PlayEvents.Add(new PlayEvent { UserId = userId, ItemId = movie.ItemId, PlayedAt = t0.AddHours(i * 2 + 1), Origin = PlayOrigin.Session });
                var marked = new PlayEvent { UserId = userId, ItemId = episode, PlayedAt = t0.AddHours(i * 2).AddMinutes(30), Origin = PlayOrigin.Manual };
                manual.Add(marked);
            }
            // Gleicher Zeitpunkt: die Id entscheidet.
            visible.Add(new PlayEvent { UserId = userId, ItemId = show.Episodes[0].ItemId, PlayedAt = t0.AddHours(10), Origin = PlayOrigin.Session });
            db.PlayEvents.AddRange(visible);
            db.PlayEvents.AddRange(manual);
            db.PlayEvents.Add(new PlayEvent { UserId = adminId, ItemId = show.Episodes[0].ItemId, PlayedAt = t0.AddDays(1), Origin = PlayOrigin.Session });
            await db.SaveChangesAsync(Ct);
        }
        var expected = visible.OrderByDescending(e => e.PlayedAt).ThenByDescending(e => e.Id).Select(e => e.Id).ToList();

        var first = await PageAsync(host, user, "?limit=4");
        Assert.Equal(4, first.Items.Count);
        Assert.NotNull(first.NextCursor);
        var second = await PageAsync(host, user, $"?limit=4&cursor={Uri.EscapeDataString(first.NextCursor)}");
        Assert.Null(second.NextCursor);
        Assert.Equal(expected, first.Items.Concat(second.Items).Select(e => e.EventId));
        Assert.All(first.Items.Concat(second.Items), e => Assert.Contains(e.Item.Id, show.Episodes.Select(x => x.ItemId)));
        Assert.All(first.Items, e => Assert.Equal(visible.Single(v => v.Id == e.EventId).Origin, e.Origin));

        var onlyManual = await PageAsync(host, user, "?origin=manual&limit=100");
        Assert.Equal(manual.OrderByDescending(e => e.PlayedAt).Select(e => e.Id), onlyManual.Items.Select(e => e.EventId));
        var all = await PageAsync(host, user, "?origin=session,import,manual&limit=100");
        Assert.Equal(visible.Count + manual.Count, all.Items.Count);

        // Fremde Events sieht der User nicht, der Admin sieht nur seine eigenen.
        var own = await PageAsync(host, admin, "");
        Assert.Equal(t0.AddDays(1), Assert.Single(own.Items).PlayedAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Broken_cursor_and_unknown_origin_are_rejected(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;

        using var cursor = await GetAsync(host, admin, "?cursor=kaputt");
        Assert.Equal(HttpStatusCode.BadRequest, cursor.StatusCode);
        Assert.Equal("item.cursor_invalid", await AuthHost.CodeAsync(cursor, Ct));
        using var origin = await GetAsync(host, admin, "?origin=session,plex");
        Assert.Equal(HttpStatusCode.BadRequest, origin.StatusCode);
        Assert.Equal("request.invalid", await AuthHost.CodeAsync(origin, Ct));
    }
}
