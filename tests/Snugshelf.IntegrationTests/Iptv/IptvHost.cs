using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.LiveTv;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Devices;
using Snugshelf.IntegrationTests.Http;
using Snugshelf.IntegrationTests.LiveTv.Schedule;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Devices;

namespace Snugshelf.IntegrationTests.Iptv;

/// <summary>
/// Host of the IPTV list, guide, auth and proxy tests (plan <c>m6-iptv</c> T4): real sign-in (<see cref="AuthHost"/>, fake
/// clock), the admin, one movie library <see cref="Movies"/> and the user <c>anna</c> with access to it and age limit 12.
/// Live TV rows come directly through <see cref="ScheduleSeed"/>; schedule requests are only recorded, so no job adds
/// programs. Keys are created through the API (<see cref="ApiKeyApi"/>).
/// </summary>
internal sealed class IptvHost : IAsyncDisposable
{
    public const string PlaylistPath = "/api/v1/iptv/channels.m3u";
    public const string GuidePath = "/api/v1/iptv/guide.xml";

    private IptvHost(AuthHost host, AuthTokens admin, Library movies)
    {
        Host = host;
        Admin = admin;
        Movies = movies;
    }

    public AuthHost Host { get; }

    public AuthTokens Admin { get; }

    public Library Movies { get; }

    public AuthTokens Anna { get; private set; } = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<IptvHost> StartAsync(DatabaseKind kind, PostgresFixture postgres, params (string Key, string? Value)[] settings)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct,
            s => s.AddSingleton<IChannelScheduleRequests>(new LiveTvApiRig.RecordingRequests()), settings);
        try
        {
            var seed = new ScheduleSeed();
            var movies = seed.Library(VideoTypeNames.Movies);
            var iptv = new IptvHost(host, admin, movies);
            await iptv.SaveAsync(seed);
            (_, iptv.Anna) = await PlaybackHarness.AddUserAsync(host, admin, "anna", [movies.Id], Ct, maxAge: 12);
            return iptv;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    public async Task SaveAsync(ScheduleSeed seed)
    {
        await using (var db = await Host.DbAsync(Ct))
            await seed.SaveAsync(db);
        Host.Service<IItemVisibilityCache>().InvalidateAll();
    }

    public Task<ApiKeyCreated> KeyAsync(AuthTokens tokens, string name = "IPTV") => ApiKeyApi.CreateAsync(Host, tokens.AccessToken, name);

    public static string WithKey(string path, string key) =>
        path + (path.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "api_key=" + Uri.EscapeDataString(key);

    /// <summary>A GET like an IPTV client: the key only in <c>api_key</c> (null: none), optional header and client address.</summary>
    public async Task<HttpResponseMessage> GetAsync(string path, string? queryKey, string? bearer = null, IPAddress? from = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, queryKey is null ? path : WithKey(path, queryKey));
        if (bearer is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (from is not null)
            ClientAddressFilter.SetOn(request, from);
        return await Host.Client.SendAsync(request, Ct);
    }

    /// <summary>Status, problem code and body of <see cref="GetAsync"/>.</summary>
    public async Task<(HttpStatusCode Status, string? Code, string Body)> ReadAsync(string path, string? queryKey, string? bearer = null, IPAddress? from = null)
    {
        using var response = await GetAsync(path, queryKey, bearer, from);
        var body = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, response.Content.Headers.ContentType?.MediaType == "application/problem+json" ? await AuthHost.CodeAsync(response, Ct) : null, body);
    }

    /// <summary>Uploads a PNG logo as the admin and returns its hash.</summary>
    public async Task<string> SetLogoAsync(Guid channelId, byte[] png)
    {
        using var content = new ByteArrayContent(png);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/channels/{channelId}/logo") { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Admin.AccessToken);
        using var response = await Host.Client.SendAsync(request, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        await using var db = await Host.DbAsync(Ct);
        return (await db.Channels.FindAsync([channelId], Ct))!.LogoHash!;
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}
