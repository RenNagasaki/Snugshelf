using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Metadata;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.LiveTv.Schedule;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Images;
using Snugshelf.Server.Http;

namespace Snugshelf.IntegrationTests.Devices;

/// <summary>
/// The key of an admin never acts as admin (D138 decision 1): admin routes 403, no admin keep lock, no foreign
/// <c>Selected</c> channel, no admin cleanup names, the admin's own age limit for <c>decide</c> and previews, no images of
/// removed items, but every library, also one created after the key. The admin's access token gets the admin view
/// everywhere. Both providers.
/// </summary>
public sealed class ApiKeyAdminViewTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Item NewMovie(Guid libraryId, string title, int? ageRating = null, DateTimeOffset? removedAt = null)
    {
        var now = DateTimeOffset.UtcNow;
        return new Item
        {
            LibraryId = libraryId, Kind = VideoKinds.Movie, Title = title, SortTitle = title, AddedAt = now, CreatedAt = now, UpdatedAt = now,
            EffectiveAgeRating = ageRating, RemovedAt = removedAt,
        };
    }

    private static async Task<(HttpStatusCode Status, string? Code, JsonElement? Body)> GetAsync(AuthHost host, string path, string credential)
    {
        using var response = await host.SendAsync(HttpMethod.Get, path, credential, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        var body = string.IsNullOrEmpty(text) ? (JsonElement?)null : JsonDocument.Parse(text).RootElement.Clone();
        var code = body is { ValueKind: JsonValueKind.Object } b && b.TryGetProperty("code", out var c) ? c.GetString() : null;
        return (response.StatusCode, code, body);
    }

    private static async Task<(HttpStatusCode Status, string? Code)> ProblemAsync(AuthHost host, string path, string credential)
    {
        var (status, code, _) = await GetAsync(host, path, credential);
        return (status, code);
    }

    private static async Task<List<Guid>> SignedImagesAsync(AuthHost host, string credential, Guid imageId)
    {
        using var response = await host.SendJsonAsync(HttpMethod.Post, "/api/v1/images/sign", credential, new { imageIds = new[] { imageId } }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<List<SignedImage>>(AuthHost.Json, Ct))!.Select(s => s.Id)];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_admins_key_is_a_non_admin_viewer_over_all_libraries(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var anna = await host.CreateUserAsync("anna", PlaybackHarness.AdminPassword, UserRole.User, Ct);
        Guid libraryId;
        await using (var db = await host.DbAsync(Ct))
            libraryId = await db.Items.Where(i => i.Id == media.ItemId).Select(i => i.LibraryId).SingleAsync(Ct);
        var plain = NewMovie(libraryId, "Plain");
        var removed = NewMovie(libraryId, "Removed", removedAt: DateTimeOffset.UtcNow);
        var image = new ItemImage { ItemId = removed.Id, Kind = ImageKind.Poster, Path = "poster.jpg" };
        var seed = new ScheduleSeed();
        var channel = seed.Channel(anna.Id, 7);
        channel.Visibility = ChannelVisibility.Selected;
        var at = DateTimeOffset.UtcNow;
        await using (var db = await host.DbAsync(Ct))
        {
            db.Items.AddRange(plain, removed);
            db.ItemImages.Add(image);
            var rule = new CleanupRule { Name = "Alt", NameKey = User.NormalizeName("Alt"), Action = CleanupAction.MoveToTrash, CreatedAt = at, ChangedAt = at };
            var candidate = new CleanupCandidate { ItemId = plain.Id, LibraryId = libraryId, DeleteAt = at.AddDays(30), Action = CleanupAction.MoveToTrash, CreatedAt = at, ChangedAt = at };
            db.CleanupRules.Add(rule);
            db.CleanupCandidates.Add(candidate);
            db.CleanupCandidateRules.Add(new CleanupCandidateRule { CandidateId = candidate.Id, RuleId = rule.Id });
            await db.SaveChangesAsync(Ct);
            await seed.SaveAsync(db);
            await db.Items.Where(i => i.Id == media.ItemId).ExecuteUpdateAsync(i => i.SetProperty(x => x.EffectiveAgeRating, 16), Ct);
            await db.Users.Where(u => u.Id == admin.UserId)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.MaxAge, 12).SetProperty(x => x.UnratedPolicy, UnratedPolicy.Show), Ct);
        }
        var key = await ApiKeyApi.CreateAsync(host, admin.AccessToken, "Admin script");
        var later = Path.Combine(host.Database.Root, "media", "later");
        Directory.CreateDirectory(later);
        Guid laterLibraryId;
        using (var created = await host.SendJsonAsync(HttpMethod.Post, "/api/v1/libraries", admin.AccessToken, new { name = "Later", type = "movies", folders = new[] { later } }, Ct))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            laterLibraryId = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("id").GetGuid();
        }
        var laterItem = NewMovie(laterLibraryId, "Later movie");
        await using (var db = await host.DbAsync(Ct))
        {
            db.Items.Add(laterItem);
            await db.SaveChangesAsync(Ct);
        }

        using (var users = await host.SendAsync(HttpMethod.Get, "/api/v1/users", key.Key, Ct))
            Assert.Equal((HttpStatusCode.Forbidden, ProblemCodes.Forbidden), (users.StatusCode, await AuthHost.CodeAsync(users, Ct)));
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(host, "/api/v1/users", admin.AccessToken)).Status);

        using (var keep = await host.SendJsonAsync(HttpMethod.Post, $"/api/v1/items/{plain.Id}/keep", key.Key, new { locked = true }, Ct))
            Assert.Equal((HttpStatusCode.Forbidden, CleanupErrors.KeepAdminOnly), (keep.StatusCode, await AuthHost.CodeAsync(keep, Ct)));
        using (var keep = await host.SendJsonAsync(HttpMethod.Post, $"/api/v1/items/{media.ItemId}/keep", admin.AccessToken, new { locked = true }, Ct))
            Assert.Equal(HttpStatusCode.OK, keep.StatusCode);

        Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.ChannelNotFound), await ProblemAsync(host, $"/api/v1/channels/{channel.Id}", key.Key));
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(host, $"/api/v1/channels/{channel.Id}", admin.AccessToken)).Status);

        var asKey = await GetAsync(host, $"/api/v1/items/{plain.Id}", key.Key);
        var asAdmin = await GetAsync(host, $"/api/v1/items/{plain.Id}", admin.AccessToken);
        Assert.Equal(HttpStatusCode.OK, asKey.Status);
        Assert.Equal(JsonValueKind.Null, asKey.Body!.Value.GetProperty("cleanup").GetProperty("ruleNames").ValueKind);
        Assert.Equal(["Alt"], asAdmin.Body!.Value.GetProperty("cleanup").GetProperty("ruleNames").EnumerateArray().Select(n => n.GetString()));

        using (var decideKey = await PlaybackHarness.SendDecideAsync(host, ApiKeyApi.AsTokens(key, admin.UserId), new { itemId = media.ItemId, deviceProfile = Profiles.Mkv }, Ct))
            Assert.Equal((HttpStatusCode.NotFound, ItemErrors.NotFound), (decideKey.StatusCode, await AuthHost.CodeAsync(decideKey, Ct)));
        using (var decideAdmin = await PlaybackHarness.SendDecideAsync(host, admin, new { itemId = media.ItemId, deviceProfile = Profiles.Mkv }, Ct))
            Assert.Equal(HttpStatusCode.OK, decideAdmin.StatusCode);
        Assert.Equal((HttpStatusCode.NotFound, ItemErrors.NotFound), await ProblemAsync(host, $"/api/v1/items/{media.ItemId}/previews", key.Key));
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(host, $"/api/v1/items/{media.ItemId}/previews", admin.AccessToken)).Status);

        Assert.Empty(await SignedImagesAsync(host, key.Key, image.Id));
        Assert.Equal([image.Id], await SignedImagesAsync(host, admin.AccessToken, image.Id));

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(host, $"/api/v1/items/{laterItem.Id}", key.Key)).Status);
    }
}
