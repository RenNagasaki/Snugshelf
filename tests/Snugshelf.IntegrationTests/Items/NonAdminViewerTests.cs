using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Metadata;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Images;
using Snugshelf.Server.Auth;

namespace Snugshelf.IntegrationTests.Items;

/// <summary>
/// The non-admin view of a principal that is not admin while the DB role is (API key, a token from before a promotion,
/// D138 decision 1): every library that is not being deleted, the own age settings, never the admin view. Both providers.
/// </summary>
public sealed class NonAdminViewerTests(PostgresFixture postgres)
{
    private const string Password = PlaybackHarness.AdminPassword;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Library NewLibrary(string name) => new() { Name = name, Type = "movies", CreatedAt = DateTimeOffset.UtcNow };

    private static Item NewMovie(Guid libraryId, string title, int? ageRating = null, DateTimeOffset? removedAt = null)
    {
        var now = DateTimeOffset.UtcNow;
        return new Item
        {
            LibraryId = libraryId, Kind = VideoKinds.Movie, Title = title, SortTitle = title, AddedAt = now, CreatedAt = now, UpdatedAt = now,
            EffectiveAgeRating = ageRating, RemovedAt = removedAt,
        };
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_db_admin_without_admin_flag_sees_every_library_with_own_age_settings_but_no_admin_view(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        var root = await host.CreateUserAsync("root", Password, UserRole.Admin, Ct);
        var anna = await host.CreateUserAsync("anna", Password, UserRole.User, Ct);
        var tokens = await host.LoginAsync("root", Password, Ct);
        var first = NewLibrary("First");
        var movie = NewMovie(first.Id, "Movie");
        await using (var db = await host.DbAsync(Ct))
        {
            db.Libraries.Add(first);
            db.Items.Add(movie);
            await db.Users.Where(u => u.Id == root.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.MaxAge, 12).SetProperty(x => x.UnratedPolicy, UnratedPolicy.Show), Ct);
            await db.SaveChangesAsync(Ct);
        }
        var cache = host.Service<IItemVisibilityCache>();

        var restricted = (await cache.GetViewerAsync(root.Id, allowAdmin: false, Ct))!;
        var full = (await cache.GetViewerAsync(root.Id, allowAdmin: true, Ct))!;
        var folder = Path.Combine(host.Database.Root, "media", "second");
        Directory.CreateDirectory(folder);
        Guid secondId;
        using (var created = await host.SendJsonAsync(HttpMethod.Post, "/api/v1/libraries", tokens.AccessToken,
            new { name = "Second", type = "movies", folders = new[] { folder } }, Ct))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            secondId = (await created.Content.ReadFromJsonAsync<IdOnly>(AuthHost.Json, Ct))!.Id;
        }
        var later = (await cache.GetViewerAsync(root.Id, allowAdmin: false, Ct))!;

        Assert.Equal((false, 12, UnratedPolicy.Show), (restricted.IsAdmin, restricted.MaxAge, restricted.UnratedPolicy));
        Assert.Equal([first.Id], restricted.LibraryIds);
        Assert.True(full.IsAdmin);
        Assert.Equal(new[] { first.Id, secondId }.Order(), later.LibraryIds.Order());
        Assert.False(later.IsAdmin);
        await using (var db = await host.DbAsync(Ct))
            Assert.Equal([movie.Id], await db.VisibleItemsFor(restricted).Select(i => i.Id).ToListAsync(Ct));
        Assert.True(await cache.CanSeeItemAsync(root.Id, movie.Id, Ct));
        var annaRestricted = (await cache.GetViewerAsync(anna.Id, allowAdmin: false, Ct))!;
        var annaNormal = (await cache.GetViewerAsync(anna.Id, Ct))!;
        Assert.Equal((false, 0), (annaRestricted.IsAdmin, annaRestricted.LibraryIds.Count));
        Assert.Equal((annaNormal.IsAdmin, annaNormal.MaxAge, annaNormal.LibraryIds.Count), (annaRestricted.IsAdmin, annaRestricted.MaxAge, annaRestricted.LibraryIds.Count));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_user_token_of_a_db_admin_cannot_decide_above_the_age_limit_or_sign_images_of_removed_items(DatabaseKind kind)
    {
        var (host, root) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, root, Ct);
        var libraryId = await LibraryOfAsync(host, media.ItemId);
        var removed = NewMovie(libraryId, "Removed", removedAt: DateTimeOffset.UtcNow);
        var image = new ItemImage { ItemId = removed.Id, Kind = ImageKind.Poster, Path = "poster.jpg" };
        await host.CreateUserAsync("anna", Password, UserRole.User, Ct);
        var userToken = await host.LoginAsync("anna", Password, Ct);
        await using (var db = await host.DbAsync(Ct))
        {
            db.Items.Add(removed);
            db.ItemImages.Add(image);
            await db.Items.Where(i => i.Id == media.ItemId).ExecuteUpdateAsync(i => i.SetProperty(x => x.EffectiveAgeRating, 16), Ct);
            // Promotion in the DB only: the token above keeps role user until the next refresh (D43).
            await db.Users.Where(u => u.Id == userToken.UserId)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.Role, UserRole.Admin).SetProperty(x => x.MaxAge, 12), Ct);
            await db.SaveChangesAsync(Ct);
        }
        var adminToken = await host.LoginAsync("anna", Password, Ct);

        using var asUser = await PlaybackHarness.SendDecideAsync(host, userToken, new { itemId = media.ItemId, deviceProfile = Profiles.Mkv }, Ct);
        using var asAdmin = await PlaybackHarness.SendDecideAsync(host, adminToken, new { itemId = media.ItemId, deviceProfile = Profiles.Mkv }, Ct);
        var signedForUser = await SignAsync(host, userToken, image.Id);
        var signedForAdmin = await SignAsync(host, adminToken, image.Id);

        Assert.Equal((SnugshelfClaims.UserRole, SnugshelfClaims.AdminRole), (userToken.Role, adminToken.Role));
        Assert.Equal(HttpStatusCode.NotFound, asUser.StatusCode);
        Assert.Equal(ItemErrors.NotFound, await AuthHost.CodeAsync(asUser, Ct));
        Assert.Equal(HttpStatusCode.OK, asAdmin.StatusCode);
        Assert.Empty(signedForUser);
        Assert.Equal([image.Id], signedForAdmin.Select(s => s.Id));
    }

    private static async Task<Guid> LibraryOfAsync(AuthHost host, Guid itemId)
    {
        await using var db = await host.DbAsync(Ct);
        return await db.Items.Where(i => i.Id == itemId).Select(i => i.LibraryId).SingleAsync(Ct);
    }

    private static async Task<IReadOnlyList<SignedImage>> SignAsync(AuthHost host, AuthTokens tokens, Guid imageId)
    {
        using var response = await host.SendJsonAsync(HttpMethod.Post, "/api/v1/images/sign", tokens.AccessToken, new { imageIds = new[] { imageId } }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<SignedImage>>(AuthHost.Json, Ct))!;
    }

    private sealed record IdOnly(Guid Id);
}
