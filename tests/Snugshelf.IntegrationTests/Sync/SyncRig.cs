using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Api;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Sync;

/// <summary>Answer of a delta-sync request: status, ids of the returned cards, the sync point header, the ETag and the problem code.</summary>
internal sealed record SyncAnswer(HttpStatusCode Status, IReadOnlyList<Guid> Ids, DateTimeOffset? SyncPoint, string? ETag, string? Code);

/// <summary><see cref="ItemHost"/> on a fake clock (D157 tests): the stamps, the sync point and the image windows follow <see cref="Time"/>.</summary>
internal sealed class SyncRig : IAsyncDisposable
{
    /// <summary>90 minutes before an image window boundary (UTC midnight) and far from the nightly chain (03:00).</summary>
    public static readonly DateTimeOffset Start = new(2026, 12, 13, 22, 30, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SyncRig(ItemHost host, FakeTimeProvider time)
    {
        Host = host;
        Time = time;
    }

    public ItemHost Host { get; }

    public FakeTimeProvider Time { get; }

    public static async Task<SyncRig> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var time = new FakeTimeProvider(Start);
        return new SyncRig(await ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<TimeProvider>(time)), time);
    }

    public static string Format(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

    /// <summary>GET with the caller's token (admin when <paramref name="userId"/> is null) and an optional <c>If-None-Match</c>.</summary>
    public async Task<SyncAnswer> GetAsync(string url, Guid? userId = null, string? ifNoneMatch = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1" + url);
        request.Headers.Authorization = userId is { } id ? TestAuth.User(id) : TestAuth.Admin(Host.AdminId);
        if (ifNoneMatch is not null)
            request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        using var response = await Host.Client.SendAsync(request, Ct);
        DateTimeOffset? syncPoint = response.Headers.TryGetValues(ItemEndpoints.SyncPointHeader, out var values)
            ? DateTimeOffset.Parse(values.Single(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal)
            : null;
        var etag = response.Headers.ETag?.Tag;
        var body = await response.Content.ReadAsStringAsync(Ct);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            var code = body.Length > 0 ? JsonDocument.Parse(body).RootElement.GetProperty("code").GetString() : null;
            return new SyncAnswer(response.StatusCode, [], syncPoint, etag, code);
        }
        var root = JsonDocument.Parse(body).RootElement;
        var list = root.ValueKind == JsonValueKind.Array ? root : root.TryGetProperty("items", out var items) ? items : root.GetProperty("ids");
        var ids = list.EnumerateArray().Select(c => c.ValueKind == JsonValueKind.String ? c.GetGuid() : c.GetProperty("id").GetGuid()).ToList();
        return new SyncAnswer(response.StatusCode, ids, syncPoint, etag, null);
    }

    /// <summary><c>GET /items</c> with <paramref name="since"/> as <c>updatedSince</c> and the page limit 500.</summary>
    public Task<SyncAnswer> ItemsAsync(Guid? userId, DateTimeOffset? since, string query = "", string? ifNoneMatch = null) =>
        GetAsync("/items?limit=500" + (since is { } s ? "&updatedSince=" + Uri.EscapeDataString(Format(s)) : "") + query, userId, ifNoneMatch);

    public Task<SyncAnswer> ChildrenAsync(Guid parentId, Guid? userId, DateTimeOffset? since) =>
        GetAsync($"/items/{parentId}/children" + (since is { } s ? "?updatedSince=" + Uri.EscapeDataString(Format(s)) : ""), userId);

    /// <summary>A full walk now (first page), its sync point.</summary>
    public async Task<DateTimeOffset> SyncPointAsync(Guid? userId)
    {
        var answer = await ItemsAsync(userId, null);
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        return answer.SyncPoint!.Value;
    }

    public async Task PutStateAsync(Guid userId, Guid itemId, object patch)
    {
        var response = await Host.SendAsync(HttpMethod.Put, $"/items/{itemId}/state", patch, userId);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    public async Task PatchItemAsync(Guid itemId, object patch)
    {
        var response = await Host.SendAsync(HttpMethod.Patch, $"/items/{itemId}", patch);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}
