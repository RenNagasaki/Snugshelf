using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Snugshelf.Cleanup.Api;
using Snugshelf.Cleanup.Rules;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Cleanup.Rules;

/// <summary>Hilfen der Regel-Tests (m4-rules): Anfragen mit Enum-Texten, Items und Historie direkt in der DB.</summary>
internal static class RuleHostExtensions
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static Task<HttpResponseMessage> SendJsonAsync(this ItemHost host, HttpMethod method, string url, object? body = null)
    {
        var request = new HttpRequestMessage(method, "/api/v1" + url) { Content = body is null ? null : JsonContent.Create(body, options: ItemHost.Json) };
        request.Headers.Authorization = TestAuth.Admin(host.AdminId);
        return host.Client.SendAsync(request, Ct);
    }

    public static async Task<CleanupRuleView> CreateRuleAsync(this ItemHost host, CleanupRuleInput input) =>
        await host.ReadAsync<CleanupRuleView>(await host.SendJsonAsync(HttpMethod.Post, "/cleanup/rules", input), HttpStatusCode.Created);

    public static async Task<string> ProblemCodeAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.GetProperty("code").GetString()!;
    }

    public static async Task<JsonElement> ProblemAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();

    public static CleanupConditionNode And(params CleanupConditionNode[] children) => new(CleanupConditionOps.And, children);

    public static CleanupConditionNode Or(params CleanupConditionNode[] children) => new(CleanupConditionOps.Or, children);

    public static CleanupConditionNode Leaf<T>(string field, string op, T value) =>
        new(Field: field, Op: op, Value: JsonSerializer.SerializeToElement(value, CleanupConditions.Json));

    public static CleanupConditionNode AddedOver(int days) => Leaf(CleanupConditionFields.AddedDaysAgo, CleanupConditionOps.Greater, days);

    public static CleanupConditionNode WatchedByAll() => Leaf(CleanupConditionFields.WatchedBy, CleanupConditionOps.Equal, "allUsers");

    /// <summary>Filme mit je einer Version (eine Datei, <paramref name="bytes"/>) in einem Kontext, hinzugefügt vor <paramref name="addedDaysAgo"/> Tagen.</summary>
    public static async Task<List<Item>> AddMoviesAsync(this ItemHost host, Guid libraryId, int count, int addedDaysAgo = 400, long bytes = 1_000, string prefix = "Film",
        string folder = "/media")
    {
        var now = DateTimeOffset.UtcNow;
        var added = now.AddDays(-addedDaysAgo);
        var items = new List<Item>(count);
        await using var db = await host.ContextAsync();
        for (var n = 0; n < count; n++)
        {
            var title = $"{prefix} {n:D5}";
            var item = new Item
            {
                LibraryId = libraryId, Kind = VideoKinds.Movie, Title = title, SortTitle = title, AddedAt = added, AddedAtSource = AddedAtSource.Scan,
                CreatedAt = added, UpdatedAt = added,
            };
            var version = new MediaVersion { ItemId = item.Id, Width = 1920, Height = 1080 };
            db.AddRange(item, version, new MediaFile { MediaVersionId = version.Id, Path = $"{folder}/{title}.mkv", Size = bytes, MTime = now });
            items.Add(item);
        }
        await db.SaveChangesAsync(Ct);
        return items;
    }

    /// <summary>User mit Zugriff auf <paramref name="libraryId"/> und Aktivität von gestern.</summary>
    public static async Task<Guid> AddActiveUserAsync(this ItemHost host, Guid libraryId, string? name = null, bool disabled = false, int? maxAge = null)
    {
        await using var db = await host.ContextAsync();
        name ??= "u" + Guid.NewGuid().ToString("N")[..8];
        var user = new User
        {
            Name = name, NameKey = User.NormalizeName(name), Role = UserRole.User, CreatedAt = DateTimeOffset.UtcNow, LastActivityAt = DateTimeOffset.UtcNow.AddDays(-1),
            Disabled = disabled, MaxAge = maxAge,
        };
        db.Users.Add(user);
        db.UserLibraryAccess.Add(new UserLibraryAccess { UserId = user.Id, LibraryId = libraryId });
        await db.SaveChangesAsync(Ct);
        return user.Id;
    }

    public static async Task WatchAsync(this ItemHost host, IEnumerable<(Guid UserId, Guid ItemId)> rows, int daysAgo = 30)
    {
        var at = DateTimeOffset.UtcNow.AddDays(-daysAgo);
        await using var db = await host.ContextAsync();
        db.UserItemStates.AddRange(rows.Select(r => new UserItemState
        {
            UserId = r.UserId, ItemId = r.ItemId, Watched = true, WatchedChangedAt = at, LastPlayedAt = at, PlayCount = 1,
        }));
        await db.SaveChangesAsync(Ct);
    }

    public static CleanupMatcher Matcher(this ItemHost host) =>
        Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<CleanupMatcher>(host.Host.Services);
}
