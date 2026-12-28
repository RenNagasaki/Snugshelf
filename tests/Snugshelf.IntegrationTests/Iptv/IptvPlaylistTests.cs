using System.Diagnostics;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.LiveTv;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.LiveTv.Schedule;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Iptv;

/// <summary>
/// <c>GET /iptv/channels.m3u</c> and the logo route (work package m6-iptv, Scope 1): the exact list of the key user's
/// channels with absolute URLs carrying the key, the audience rules (age limit, private channels, an admin's key with
/// every library but the admin's own age limit), the logo with its cache header and its 404s, and the request log line
/// with the key masked. Both providers.
/// </summary>
public sealed class IptvPlaylistTests(PostgresFixture postgres)
{
    private const string Root = "http://localhost/api/v1/iptv";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Entry(Channel channel, string query, string? logoHash) =>
        $"#EXTINF:-1 tvg-id=\"{channel.Id:N}\" tvg-chno=\"{channel.Number}\" tvg-name=\"{channel.Name}\""
        + (logoHash is null ? "" : $" tvg-logo=\"{Root}/channels/{channel.Id}/logo{query}&v={logoHash}\"")
        + $" group-title=\"Snugshelf\",{channel.Name}\n"
        + "#KODIPROP:inputstream=inputstream.adaptive\n#KODIPROP:mimetype=application/vnd.apple.mpegurl\n"
        + $"{Root}/channels/{channel.Id}/stream.m3u8{query}\n";

    private static IEnumerable<string> Numbers(string playlist) =>
        playlist.Split('\n').Where(l => l.StartsWith("#EXTINF", StringComparison.Ordinal))
            .Select(l => l[(l.IndexOf("tvg-chno=\"", StringComparison.Ordinal) + 10)..].Split('"')[0]);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_list_is_the_exact_text_of_the_visible_channels_by_number_with_absolute_urls_carrying_the_key(DatabaseKind kind)
    {
        await using var iptv = await IptvHost.StartAsync(kind, postgres);
        var seed = new ScheduleSeed();
        var stitch = seed.Channel(iptv.Admin.UserId, 11);
        stitch.Playback = ChannelPlayback.ClientStitching;
        var live = seed.Channel(iptv.Admin.UserId, 10);
        live.Playback = ChannelPlayback.LiveHls;
        seed.Channel(iptv.Admin.UserId, 12, ageRating: 16);
        seed.Channel(iptv.Admin.UserId, 13).Visibility = ChannelVisibility.Private;
        await iptv.SaveAsync(seed);
        var hash = await iptv.SetLogoAsync(live.Id, LogoApiTests.Png(8, 8));
        var key = await iptv.KeyAsync(iptv.Anna);

        using var response = await iptv.GetAsync(IptvHost.PlaylistPath, key.Key);
        var text = await response.Content.ReadAsStringAsync(Ct);

        var query = "?api_key=" + Uri.EscapeDataString(key.Key);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("audio/x-mpegurl; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Equal("private, no-store", response.Headers.NonValidated["Cache-Control"].ToString());
        Assert.Equal(
            $"#EXTM3U url-tvg=\"{Root}/guide.xml{query}\" x-tvg-url=\"{Root}/guide.xml{query}\"\n" + Entry(live, query, hash) + Entry(stitch, query, null),
            text);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_admins_key_lists_channels_over_every_library_but_not_above_the_admins_own_age_limit(DatabaseKind kind)
    {
        await using var iptv = await IptvHost.StartAsync(kind, postgres);
        var seed = new ScheduleSeed();
        var other = seed.Library(VideoTypeNames.Movies);
        seed.Channel(iptv.Admin.UserId, 10);
        seed.Channel(iptv.Admin.UserId, 11, ageRating: 16);
        var annas = seed.Channel(iptv.Anna.UserId, 20);
        seed.Channel(iptv.Anna.UserId, 21, ageRating: 16);
        seed.Channel(iptv.Anna.UserId, 22).Visibility = ChannelVisibility.Selected;
        await iptv.SaveAsync(seed);
        await using (var db = await iptv.Host.DbAsync(Ct))
        {
            db.ChannelLibraries.Add(new ChannelLibrary { ChannelId = annas.Id, LibraryId = other.Id });
            await db.SaveChangesAsync(Ct);
            await db.Users.Where(u => u.Id == iptv.Admin.UserId).ExecuteUpdateAsync(u => u.SetProperty(x => x.MaxAge, 12), Ct);
        }
        iptv.Host.Service<IItemVisibilityCache>().InvalidateAll();
        var key = await iptv.KeyAsync(iptv.Admin);

        var answer = await iptv.ReadAsync(IptvHost.PlaylistPath, key.Key);

        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal(["10", "11", "20"], Numbers(answer.Body));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_logo_answers_with_the_cache_header_and_404_without_access_or_with_a_stale_hash(DatabaseKind kind)
    {
        await using var iptv = await IptvHost.StartAsync(kind, postgres);
        var seed = new ScheduleSeed();
        var visible = seed.Channel(iptv.Admin.UserId, 10);
        var mature = seed.Channel(iptv.Admin.UserId, 12, ageRating: 16);
        var plain = seed.Channel(iptv.Admin.UserId, 14);
        await iptv.SaveAsync(seed);
        var png = LogoApiTests.Png(8, 8, 64);
        var hash = await iptv.SetLogoAsync(visible.Id, png);
        var matureHash = await iptv.SetLogoAsync(mature.Id, png);
        var key = await iptv.KeyAsync(iptv.Anna);
        var playlist = (await iptv.ReadAsync(IptvHost.PlaylistPath, key.Key)).Body;
        var logoUrl = new Uri(playlist.Split('\n')[1].Split("tvg-logo=\"")[1].Split('"')[0]);

        using var logo = await iptv.Host.Client.GetAsync(logoUrl.PathAndQuery, Ct);
        var bytes = await logo.Content.ReadAsByteArrayAsync(Ct);
        var stale = await iptv.ReadAsync($"/api/v1/iptv/channels/{visible.Id}/logo?v=0000", key.Key);
        var noHash = await iptv.ReadAsync($"/api/v1/iptv/channels/{visible.Id}/logo", key.Key);
        var noAccess = await iptv.ReadAsync($"/api/v1/iptv/channels/{mature.Id}/logo?v={matureHash}", key.Key);
        var noLogo = await iptv.ReadAsync($"/api/v1/iptv/channels/{plain.Id}/logo?v={hash}", key.Key);
        var noKey = await iptv.ReadAsync($"/api/v1/iptv/channels/{visible.Id}/logo?v={hash}", null);

        Assert.Equal($"/api/v1/iptv/channels/{visible.Id}/logo", logoUrl.AbsolutePath);
        Assert.Equal(HttpStatusCode.OK, logo.StatusCode);
        Assert.Equal("image/png", logo.Content.Headers.ContentType?.MediaType);
        Assert.Equal("private, max-age=31536000, immutable", logo.Headers.NonValidated["Cache-Control"].ToString());
        Assert.Equal(png, bytes);
        foreach (var missing in new[] { stale, noHash, noAccess, noLogo })
            Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.ChannelNotFound), (missing.Status, missing.Code));
        Assert.Equal((HttpStatusCode.Unauthorized, Snugshelf.Server.Http.ProblemCodes.Unauthorized), (noKey.Status, noKey.Code));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_request_log_line_masks_a_valid_key_and_a_short_api_key_value(DatabaseKind kind)
    {
        await using var iptv = await IptvHost.StartAsync(kind, postgres);
        var key = await iptv.KeyAsync(iptv.Anna);

        Assert.Equal(HttpStatusCode.OK, (await iptv.ReadAsync(IptvHost.PlaylistPath, key.Key)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await iptv.ReadAsync(IptvHost.GuidePath, "0123456789")).Status);
        var lines = await RequestLinesAsync(iptv, 2);

        Assert.Equal(
            ["HTTP GET /api/v1/iptv/channels.m3u?api_key=*** responded 200", "HTTP GET /api/v1/iptv/guide.xml?api_key=*** responded 401"],
            lines.Select(l => l[..l.IndexOf(" in ", StringComparison.Ordinal)]));
        Assert.DoesNotContain(iptv.Host.Host.Logs.RenderedWithProperties(), l => l.Contains(key.Key, StringComparison.Ordinal) || l.Contains("0123456789", StringComparison.Ordinal));
    }

    /// <summary>The request log lines of the IPTV routes; the line follows the response, so wait (bounded) until all are there.</summary>
    private static async Task<List<string>> RequestLinesAsync(IptvHost iptv, int count)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            var lines = iptv.Host.Host.Logs.Events.Select(e => e.RenderMessage(System.Globalization.CultureInfo.InvariantCulture))
                .Where(l => l.StartsWith("HTTP GET /api/v1/iptv/", StringComparison.Ordinal)).ToList();
            if (lines.Count >= count || Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(5))
                return lines;
            await Task.Delay(10, Ct);
        }
    }
}
