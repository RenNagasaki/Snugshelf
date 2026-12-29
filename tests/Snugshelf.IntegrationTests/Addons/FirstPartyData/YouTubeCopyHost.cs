using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.YouTube;
using Snugshelf.IntegrationTests.Addons.FirstParty;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Addons.FirstPartyData;

/// <summary>
/// A database the image with the built-in YouTube code ran on, and starts of an image that brings the First-party fixture
/// under the id <c>snugshelf.youtube</c> together with the real data copy. The clock stands still at <see cref="Now"/>.
/// </summary>
internal sealed class YouTubeCopyHost : IDisposable
{
    public const string ChannelA = "UCaaaaaaaaaaaaaaaaaaaaaa";
    public const string ChannelB = "UCbbbbbbbbbbbbbbbbbbbbbb";
    public const string ClientId = "client-1.apps.example";
    public const string ClientSecret = "GOCSPX-copy-test-secret";
    public const string Token = "1//copy-test-token";

    public static readonly DateTimeOffset Now = new(2026, 12, 16, 20, 0, 0, TimeSpan.Zero);

    private readonly FirstPartyHost _images;
    private string? _bundle;

    private YouTubeCopyHost(FirstPartyHost images) => _images = images;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public FirstPartyHost Images => _images;

    /// <summary><see cref="Token"/> and <see cref="ClientSecret"/> as the built-in code stored them.</summary>
    public string EncryptedToken { get; private set; } = "";

    public string EncryptedSecret { get; private set; } = "";

    public static async Task<YouTubeCopyHost> CreateAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var host = new YouTubeCopyHost(await FirstPartyHost.CreateAsync(kind, postgres));
        await host._images.StartOnceAsync(Path.Combine(host._images.Db.Root, "no-bundle"), old =>
        {
            var protection = old.Host.Services.GetRequiredService<IDataProtectionProvider>();
            host.EncryptedToken = protection.CreateProtector("youtube-account").Protect(Token);
            host.EncryptedSecret = protection.CreateProtector("youtube-oauth").Protect(ClientSecret);
            return Task.FromResult(0);
        }, FixedClock);
        return host;
    }

    public SnugshelfDbContext Context() => _images.Db.CreateContexts().CreateDbContext();

    public async Task SeedAsync(Action<SnugshelfDbContext> seed)
    {
        await using var db = Context();
        seed(db);
        await db.SaveChangesAsync(Ct);
    }

    public async Task<Guid> AddUserAsync(string? notificationPrefs = null)
    {
        var name = "u" + Guid.NewGuid().ToString("N")[..8];
        var user = new User { Name = name, NameKey = User.NormalizeName(name), Role = UserRole.User, CreatedAt = Now, NotificationPrefs = notificationPrefs };
        await SeedAsync(db => db.Users.Add(user));
        return user.Id;
    }

    public async Task SetClientAsync(string? clientId, string? encryptedSecret)
    {
        await using var db = Context();
        await db.ServerSettings.ExecuteUpdateAsync(u => u.SetProperty(s => s.YouTubeOAuthClientId, clientId)
            .SetProperty(s => s.YouTubeOAuthClientSecretEncrypted, encryptedSecret), Ct);
    }

    /// <summary>An active link of the user as the built-in code stores it.</summary>
    public YouTubeAccountLink Link(Guid user, Action<YouTubeAccountLink>? change = null)
    {
        var link = new YouTubeAccountLink
        {
            UserId = user, RefreshTokenEncrypted = EncryptedToken, ClientIdAtLink = ClientId, State = YouTubeAccountLink.Active, LinkedAt = Now.AddDays(-15),
            FeedBaselineAt = Now.AddDays(-15), GoogleChannelId = "UCownownownownownownownw", Title = "My channel", TitleRefreshedAt = Now.AddDays(-1),
        };
        change?.Invoke(link);
        return link;
    }

    public static UserNotification Notification(Guid user, string videoId, string kind = YouTubeOldRows.OldNotificationKind) =>
        new() { UserId = user, Kind = kind, DedupeKey = "yt:" + videoId, PayloadJson = $$"""{"videoId":"{{videoId}}"}""", CreatedAt = Now.AddHours(-2) };

    /// <summary>Starts the image with the addon and the copy, runs <paramref name="read"/> and stops it.</summary>
    public Task<T> StartAsync<T>(Func<ItemHost, Task<T>> read, Action<IServiceCollection>? services = null)
    {
        _bundle ??= _images.Bundle(_images.Package(id: YouTubeStoreLayout.AddonId));
        return _images.StartOnceAsync(_bundle, read, s =>
        {
            FixedClock(s);
            services?.Invoke(s);
        });
    }

    public Task<AddonState> StateAsync() => _images.StateAsync(YouTubeStoreLayout.AddonId);

    /// <summary>The stored rows of the addon a client could list, <c>key</c> to JSON; <paramref name="user"/> null = the global ones.</summary>
    public async Task<Dictionary<string, string>> StoredAsync(Guid? user)
    {
        await using var db = Context();
        return await db.AddonData.AsNoTracking().Where(d => d.AddonId == YouTubeStoreLayout.AddonId && d.UserId == user && !d.Key.StartsWith("$"))
            .ToDictionaryAsync(d => d.Key, d => d.Value, Ct);
    }

    private static void FixedClock(IServiceCollection services) => services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));

    public void Dispose() => _images.Db.Dispose();
}
