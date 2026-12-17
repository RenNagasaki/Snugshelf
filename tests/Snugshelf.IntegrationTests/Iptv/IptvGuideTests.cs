using System.Globalization;
using System.Net;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.LiveTv.Schedule;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Items;

namespace Snugshelf.IntegrationTests.Iptv;

/// <summary>
/// <c>GET /iptv/guide.xml</c> (work package m6-iptv, Scope 1): XMLTV of the visible channels over now - 1 h to now +
/// <c>LiveTv:HorizonHours</c> (30 h here, read in two windows), without duplicates, exact times, the episode, movie,
/// hidden item and item-less mappings, no programme of a hidden channel; and <c>ItemService.GuideDetailsAsync</c> giving
/// details of visible items only. Both providers.
/// </summary>
public sealed class IptvGuideTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Scene(Channel Visible, Channel Hidden, Channel Empty, Item Movie, Item Show, Item Episode, Item Secret, Item Removed,
        DateTimeOffset Base);

    /// <summary>
    /// Channel 1 (visible) has 19 back-to-back 2 h programs from <c>Base - 4 h</c>, by k % 4: movie, episode, hidden movie
    /// (rating 16 above anna's 12), no item. Channel 2 is private to the admin with two programs, channel 3 is visible and empty.
    /// <c>Base</c> is the clock floored to the minute minus one minute, so now lies strictly inside the program at <c>Base</c>.
    /// </summary>
    private static async Task<Scene> SceneAsync(IptvHost iptv)
    {
        var now = iptv.Host.Clock.GetUtcNow();
        var start = new DateTimeOffset(now.UtcTicks - (now.UtcTicks % TimeSpan.TicksPerMinute), TimeSpan.Zero).AddMinutes(-1);
        var seed = new ScheduleSeed();
        var movie = seed.Item(iptv.Movies, VideoKinds.Movie, "Heist", rating: 12);
        movie.Year = 2001;
        movie.Summary = "A heist & a <getaway>.";
        var show = seed.Item(iptv.Movies, VideoKinds.Show, "The Show", rating: 6);
        var season = seed.Item(iptv.Movies, VideoKinds.Season, "Season 2", show, index: 2, rating: 6);
        var episode = seed.Item(iptv.Movies, VideoKinds.Episode, "Pilot", season, index: 3, rating: 6, seasonNumber: 2);
        episode.Summary = "The first one.";
        episode.Year = 2020;
        var secret = seed.Item(iptv.Movies, VideoKinds.Movie, "Secret", rating: 16);
        secret.Summary = "Hidden.";
        var removed = seed.Item(iptv.Movies, VideoKinds.Movie, "Gone", rating: 12, removedAt: start);
        var visible = seed.Channel(iptv.Admin.UserId, 1);
        var hidden = seed.Channel(iptv.Admin.UserId, 2);
        hidden.Visibility = ChannelVisibility.Private;
        var empty = seed.Channel(iptv.Admin.UserId, 3);
        await iptv.SaveAsync(seed);

        await using var db = await iptv.Host.DbAsync(Ct);
        for (var k = 0; k < 19; k++)
        {
            var (itemId, title) = (k % 4) switch
            {
                0 => ((Guid?)movie.Id, "Heist night"),
                1 => (episode.Id, "Episode slot"),
                2 => (secret.Id, "Late film"),
                _ => (null, "Off air"),
            };
            db.ChannelPrograms.Add(Program(visible, k + 1, start.AddHours(-4 + (2 * k)), itemId, title));
        }
        db.ChannelPrograms.Add(Program(hidden, 1, start, movie.Id, "Hidden channel"));
        db.ChannelPrograms.Add(Program(hidden, 2, start.AddHours(2), movie.Id, "Hidden channel"));
        await db.SaveChangesAsync(Ct);
        return new Scene(visible, hidden, empty, movie, show, episode, secret, removed, start);
    }

    private static ChannelProgram Program(Channel channel, long group, DateTimeOffset start, Guid? itemId, string title) => new()
    {
        ChannelId = channel.Id, GroupId = group, Role = ProgramRole.Content, StartsAt = start, EndsAt = start.AddHours(2), ItemId = itemId,
        Title = title, InPointTicks = 0, OutPointTicks = TimeSpan.FromHours(2).Ticks,
    };

    private static string Time(DateTimeOffset value) => value.UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + " +0000";

    private static string Shape(XElement element) => string.Join(" | ", element.Elements().Select(e =>
        e.Name.LocalName + string.Concat(e.Attributes().Select(a => $"[{a.Name.LocalName}={a.Value}]")) + "=" + e.Value));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_guide_lists_visible_channels_and_maps_programmes_over_more_than_24_hours_without_duplicates(DatabaseKind kind)
    {
        await using var iptv = await IptvHost.StartAsync(kind, postgres, ("LiveTv:HorizonHours", "30"));
        var scene = await SceneAsync(iptv);
        var key = await iptv.KeyAsync(iptv.Anna);

        using var response = await iptv.GetAsync(IptvHost.GuidePath, key.Key);
        var xml = XDocument.Parse(await response.Content.ReadAsStringAsync(Ct));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/xml; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Equal("private, no-store", response.Headers.NonValidated["Cache-Control"].ToString());
        var tv = xml.Root!;
        Assert.Equal(("tv", "Snugshelf"), (tv.Name.LocalName, tv.Attribute("generator-info-name")?.Value));
        Assert.Equal(
            [$"{scene.Visible.Id:N}: display-name=Channel 1 | display-name=1", $"{scene.Empty.Id:N}: display-name=Channel 3 | display-name=3"],
            tv.Elements("channel").Select(c => $"{c.Attribute("id")!.Value}: {Shape(c)}"));
        var programmes = tv.Elements("programme").ToList();
        Assert.All(programmes, p => Assert.Equal(scene.Visible.Id.ToString("N"), p.Attribute("channel")!.Value));
        var expectedStarts = Enumerable.Range(1, 17).Select(k => Time(scene.Base.AddHours(-4 + (2 * k)))).ToList();
        Assert.Equal(expectedStarts, programmes.Select(p => p.Attribute("start")!.Value));
        Assert.True(DateTimeOffset.ParseExact(programmes[^1].Attribute("stop")!.Value, "yyyyMMddHHmmss zzz", System.Globalization.CultureInfo.InvariantCulture)
            - DateTimeOffset.ParseExact(programmes[0].Attribute("start")!.Value, "yyyyMMddHHmmss zzz", System.Globalization.CultureInfo.InvariantCulture) > TimeSpan.FromHours(24));

        string ProgrammeAt(int k) => Shape(Assert.Single(programmes, p => p.Attribute("start")!.Value == Time(scene.Base.AddHours(-4 + (2 * k)))));
        var episodeStart = programmes[0];
        Assert.Equal((Time(scene.Base.AddHours(-2)), Time(scene.Base)), (episodeStart.Attribute("start")!.Value, episodeStart.Attribute("stop")!.Value));
        Assert.Equal("title=The Show | sub-title=Pilot | desc=The first one. | category[lang=en]=Series | episode-num[system=xmltv_ns]=1.2. | "
            + "episode-num[system=onscreen]=S02E03", ProgrammeAt(1));
        Assert.Equal("title=Late film", ProgrammeAt(2));
        Assert.Equal("title=Off air", ProgrammeAt(3));
        Assert.Equal("title=Heist night | desc=A heist & a <getaway>. | date=2001 | category[lang=en]=Movie", ProgrammeAt(4));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Guide_details_cover_visible_items_only(DatabaseKind kind)
    {
        await using var iptv = await IptvHost.StartAsync(kind, postgres);
        var scene = await SceneAsync(iptv);
        var items = iptv.Host.Host.Services.GetRequiredService<ItemService>();
        var viewer = (await items.ViewerAsync(iptv.Anna.UserId, isAdmin: false, Ct))!;

        var details = await items.GuideDetailsAsync(viewer,
            [scene.Movie.Id, scene.Episode.Id, scene.Secret.Id, scene.Show.Id, scene.Removed.Id, Guid.CreateVersion7(), scene.Movie.Id], Ct);
        var none = await items.GuideDetailsAsync(viewer, [], Ct);

        Assert.Equal(
            [
                new ItemGuideDetails(scene.Movie.Id, VideoKinds.Movie, "Heist", null, null, null, 2001, "A heist & a <getaway>."),
                new ItemGuideDetails(scene.Episode.Id, VideoKinds.Episode, "Pilot", "The Show", 2, 3, 2020, "The first one."),
                new ItemGuideDetails(scene.Show.Id, VideoKinds.Show, "The Show", null, null, null, null, null),
            ],
            details.OrderBy(d => d.Title, StringComparer.Ordinal));
        Assert.Empty(none);
    }
}
