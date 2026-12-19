using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Images;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>
/// <c>POST /images/sign</c> (D157 (7)): <c>expiresAt</c> is the expiry of the token just signed, the end of the image
/// window after the current one (D17), unknown and invisible ids stay out, more than 500 distinct ids answer 400. Both providers.
/// </summary>
public sealed class ImageSignTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Early in the image window of 2026-12-13 (UTC), after the nightly chain (03:00).</summary>
    private static readonly DateTimeOffset Start = new(2026, 12, 13, 4, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset EndOfNextWindow = new(2026, 12, 15, 0, 0, 0, TimeSpan.Zero);

    private sealed record Scene(ItemHost Host, FakeTimeProvider Time, Guid User, Guid Visible, Guid Hidden) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private async Task<Scene> StartAsync(DatabaseKind kind)
    {
        var time = new FakeTimeProvider(Start);
        var host = await ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<TimeProvider>(time));
        var shared = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var other = await host.CreateLibraryAsync("Other", ItemHost.Movies, host.Folder("other"));
        var visible = await host.AddItemAsync(shared.Id, VideoKinds.Movie, "Visible");
        var hidden = await host.AddItemAsync(other.Id, VideoKinds.Movie, "Hidden");
        var visiblePoster = new ItemImage { ItemId = visible.Id, Kind = ImageKind.Poster, Path = "posters/visible.jpg" };
        var hiddenPoster = new ItemImage { ItemId = hidden.Id, Kind = ImageKind.Poster, Path = "posters/hidden.jpg" };
        await using (var db = await host.ContextAsync())
        {
            db.ItemImages.AddRange(visiblePoster, hiddenPoster);
            await db.SaveChangesAsync(Ct);
        }
        var user = await host.AddUserAsync();
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { shared.Id } })).StatusCode);
        return new Scene(host, time, user, visiblePoster.Id, hiddenPoster.Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task ExpiresAt_is_the_end_of_the_next_window_anywhere_inside_the_current_one(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind);

        var early = await scene.Host.ReadAsync<List<SignedImage>>(
            await scene.Host.SendAsync(HttpMethod.Post, "/images/sign", new { imageIds = new[] { scene.Visible } }, userId: scene.User));
        scene.Time.Advance(TimeSpan.FromHours(19));
        var late = await scene.Host.ReadAsync<List<SignedImage>>(
            await scene.Host.SendAsync(HttpMethod.Post, "/images/sign", new { imageIds = new[] { scene.Visible } }, userId: scene.User));

        Assert.Equal(EndOfNextWindow, Assert.Single(early).ExpiresAt);
        Assert.Equal(EndOfNextWindow, Assert.Single(late).ExpiresAt);
        Assert.Equal($"api/v1/images/{scene.Visible}?st=", early[0].Url[..(early[0].Url.IndexOf('=', StringComparison.Ordinal) + 1)]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unknown_and_invisible_ids_are_left_out(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind);

        var signed = await scene.Host.ReadAsync<List<SignedImage>>(await scene.Host.SendAsync(HttpMethod.Post, "/images/sign",
            new { imageIds = new[] { scene.Hidden, Guid.CreateVersion7(), scene.Visible, scene.Visible } }, userId: scene.User));

        Assert.Equal([scene.Visible], signed.Select(s => s.Id));
        Assert.Equal(EndOfNextWindow, signed[0].ExpiresAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task More_than_500_distinct_ids_answer_400_and_500_with_repeats_are_signed(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind);
        var tooMany = Enumerable.Range(0, ImageService.MaxSignIds).Select(_ => Guid.CreateVersion7()).Append(scene.Visible).ToArray();

        var rejected = await scene.Host.SendAsync(HttpMethod.Post, "/images/sign", new { imageIds = tooMany }, userId: scene.User);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal("request.invalid", await ItemHost.CodeAsync(rejected));

        var withRepeats = tooMany[1..].Append(scene.Visible).ToArray();
        var signed = await scene.Host.ReadAsync<List<SignedImage>>(
            await scene.Host.SendAsync(HttpMethod.Post, "/images/sign", new { imageIds = withRepeats }, userId: scene.User));
        Assert.Equal([scene.Visible], signed.Select(s => s.Id));
    }
}
