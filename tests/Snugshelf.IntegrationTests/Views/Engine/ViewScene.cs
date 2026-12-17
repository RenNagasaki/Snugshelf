using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Views.Engine;

/// <summary>
/// A host with the libraries "Filme" (visible to <see cref="User"/>) and "Privat" (hidden from them), the movie Arrival
/// (poster, one file) in Filme, the movie Secret in Privat, a fake clock and the registered kit catalogues.
/// </summary>
internal sealed class ViewScene : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 13, 20, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ViewScene(ItemHost host, FakeTimeProvider time) => (Host, Time) = (host, time);

    public ItemHost Host { get; private set; }

    public FakeTimeProvider Time { get; }

    public ViewTestKit Kit { get; private set; } = null!;

    public KitUser User { get; private set; } = null!;

    public KitUser Admin => new(Host.AdminId, Admin: true);

    public Guid MoviesId { get; private set; }

    public Guid HiddenId { get; private set; }

    public Item Arrival { get; private set; } = null!;

    public Item Secret { get; private set; } = null!;

    public static async Task<ViewScene> StartAsync(DatabaseKind kind, PostgresFixture postgres, Action<IServiceCollection>? services = null)
    {
        var time = new FakeTimeProvider(Start);
        var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            s.AddSingleton<TimeProvider>(time);
            services?.Invoke(s);
        });
        var scene = new ViewScene(host, time);
        try
        {
            await scene.SeedAsync();
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
        return scene;
    }

    private async Task SeedAsync()
    {
        var movies = await Host.CreateLibraryAsync("Filme", ItemHost.Movies, Host.Folder("movies"));
        var hidden = await Host.CreateLibraryAsync("Privat", ItemHost.Movies, Host.Folder("private"));
        MoviesId = movies.Id;
        HiddenId = hidden.Id;
        Arrival = await Host.AddItemAsync(movies.Id, VideoKinds.Movie, "Arrival", file: Path.Combine(Host.Folder("movies"), "arrival.mkv"));
        Secret = await Host.AddItemAsync(hidden.Id, VideoKinds.Movie, "Secret", file: Path.Combine(Host.Folder("private"), "secret.mkv"));
        await using (var db = await Host.ContextAsync())
        {
            db.ItemImages.Add(new ItemImage { ItemId = Arrival.Id, Kind = ImageKind.Poster, Path = "posters/arrival.jpg" });
            await db.SaveChangesAsync(Ct);
        }
        User = new KitUser(await BrowseSeed.UserAsync(Host, movies.Id), Admin: false);
        Kit = await ViewTestKit.CreateAsync(Host.Host, Host.Client, User.Auth);
    }

    /// <summary>Restarts the host on the same database with <paramref name="services"/>; the registered catalogues stay.</summary>
    public async Task RestartAsync(Action<IServiceCollection> services)
    {
        Host = await Host.RestartAsync(s =>
        {
            s.AddSingleton<TimeProvider>(Time);
            services(s);
        });
        Kit = Kit.On(Host.Host, Host.Client);
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}
