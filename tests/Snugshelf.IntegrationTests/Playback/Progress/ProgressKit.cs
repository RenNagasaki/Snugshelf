using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.Server.Auth;

namespace Snugshelf.IntegrationTests.Playback.Progress;

/// <summary>Kleine Helfer der Tests von <c>m3-progress</c> über <see cref="PlaybackHarness"/> hinaus (Lesen von Zustand und Events).</summary>
internal static class ProgressKit
{
    public static long Minutes(double minutes) => TimeSpan.FromMinutes(minutes).Ticks;

    public static async Task<Guid> UserIdAsync(AuthHost host, string name, CancellationToken cancellationToken)
    {
        await using var db = await host.DbAsync(cancellationToken);
        return await db.Users.Where(u => u.Name == name).Select(u => u.Id).SingleAsync(cancellationToken);
    }

    public static async Task<UserItemState?> StateAsync(AuthHost host, Guid userId, Guid itemId, CancellationToken cancellationToken)
    {
        await using var db = await host.DbAsync(cancellationToken);
        return await db.UserItemStates.AsNoTracking().SingleOrDefaultAsync(s => s.UserId == userId && s.ItemId == itemId, cancellationToken);
    }

    public static async Task<List<PlayEvent>> EventsAsync(AuthHost host, Guid userId, Guid itemId, CancellationToken cancellationToken)
    {
        await using var db = await host.DbAsync(cancellationToken);
        return await db.PlayEvents.AsNoTracking().Where(e => e.UserId == userId && e.ItemId == itemId)
            .OrderBy(e => e.PlayedAt).ToListAsync(cancellationToken);
    }

    /// <summary><c>PUT /items/{id}/state</c>, erwartet 200.</summary>
    public static async Task SetStateAsync(AuthHost host, AuthTokens tokens, Guid itemId, object patch, CancellationToken cancellationToken)
    {
        using var response = await host.SendJsonAsync(HttpMethod.Put, $"/api/v1/items/{itemId}/state", tokens.AccessToken, patch, cancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(cancellationToken));
    }

    public sealed record Card(Guid Id);

    public sealed record Hub(string Key, Guid? LibraryId, List<Card> Items);

    public sealed record Home(List<Hub> Hubs);

    /// <summary>Items eines Hubs aus <c>GET /home</c> (leer, wenn der Hub fehlt).</summary>
    public static async Task<List<Guid>> HubAsync(AuthHost host, AuthTokens tokens, string key, CancellationToken cancellationToken)
    {
        using var response = await host.SendAsync(HttpMethod.Get, "/api/v1/home", tokens.AccessToken, cancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(cancellationToken));
        var home = (await response.Content.ReadFromJsonAsync<Home>(PlaybackHarness.Json, cancellationToken))!;
        return home.Hubs.Where(h => h.Key == key).SelectMany(h => h.Items).Select(c => c.Id).ToList();
    }
}
