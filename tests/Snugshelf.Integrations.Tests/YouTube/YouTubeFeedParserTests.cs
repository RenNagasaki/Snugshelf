using System.Text;
using Snugshelf.Core.Entities;
using Snugshelf.Integrations.YouTube;

namespace Snugshelf.Integrations.Tests.YouTube;

/// <summary>The channel RSS feed (shape of a recorded <c>feeds/videos.xml</c> answer, values invented).</summary>
public sealed class YouTubeFeedParserTests
{
    public const string ChannelId = "UCabcdefghijklmnopqrstuv";

    public const string Recorded = """
        <?xml version="1.0" encoding="UTF-8"?>
        <feed xmlns:yt="http://www.youtube.com/xml/schemas/2015" xmlns:media="http://search.yahoo.com/mrss/" xmlns="http://www.w3.org/2005/Atom">
         <link rel="self" href="http://www.youtube.com/feeds/videos.xml?channel_id=UCabcdefghijklmnopqrstuv"/>
         <id>yt:channel:abcdefghijklmnopqrstuv</id>
         <yt:channelId>abcdefghijklmnopqrstuv</yt:channelId>
         <title>Werkstatt Kanal</title>
         <link rel="alternate" href="https://www.youtube.com/channel/UCabcdefghijklmnopqrstuv"/>
         <author>
          <name>Werkstatt Kanal</name>
          <uri>https://www.youtube.com/channel/UCabcdefghijklmnopqrstuv</uri>
         </author>
         <published>2019-03-01T10:00:00+00:00</published>
         <entry>
          <id>yt:video:AAAAAAAAAA1</id>
          <yt:videoId>AAAAAAAAAA1</yt:videoId>
          <yt:channelId>UCabcdefghijklmnopqrstuv</yt:channelId>
          <title>Ein Regal bauen &amp; lackieren</title>
          <link rel="alternate" href="https://www.youtube.com/watch?v=AAAAAAAAAA1"/>
          <author><name>Werkstatt Kanal</name><uri>https://www.youtube.com/channel/UCabcdefghijklmnopqrstuv</uri></author>
          <published>2026-12-10T15:00:06+00:00</published>
          <updated>2026-12-11T08:12:00+00:00</updated>
          <media:group>
           <media:title>Ein Regal bauen &amp; lackieren</media:title>
           <media:content url="https://www.youtube.com/v/AAAAAAAAAA1?version=3" type="application/x-shockwave-flash" width="640" height="390"/>
           <media:thumbnail url="https://i3.ytimg.com/vi/AAAAAAAAAA1/hqdefault.jpg" width="480" height="360"/>
           <media:description>Teil 1</media:description>
          </media:group>
         </entry>
         <entry>
          <id>yt:video:BBBBBBBBBB2</id>
          <yt:videoId>BBBBBBBBBB2</yt:videoId>
          <yt:channelId>UCabcdefghijklmnopqrstuv</yt:channelId>
          <title>Werkzeug Review</title>
          <published>2026-12-08T09:30:00-02:00</published>
         </entry>
        </feed>
        """;

    private static YouTubeFeed? Parse(string xml) => YouTubeFeedParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(xml)));

    [Fact]
    public void A_recorded_feed_gives_title_and_entries_in_feed_order_with_utc_times()
    {
        var feed = Parse(Recorded);

        Assert.NotNull(feed);
        Assert.Equal("Werkstatt Kanal", feed.Title);
        // A feed-level yt:channelId without the UC prefix (seen in answers) does not count as a channel id.
        Assert.Null(feed.ChannelId);
        Assert.Equal(
        [
            new YouTubeFeedEntry("AAAAAAAAAA1", "Ein Regal bauen & lackieren", new DateTimeOffset(2026, 12, 10, 15, 0, 6, TimeSpan.Zero)),
            new YouTubeFeedEntry("BBBBBBBBBB2", "Werkzeug Review", new DateTimeOffset(2026, 12, 8, 11, 30, 0, TimeSpan.Zero)),
        ], feed.Entries);
    }

    [Fact]
    public void A_feed_level_channel_id_with_prefix_is_kept()
    {
        var feed = Parse(Recorded.Replace("<yt:channelId>abcdefghijklmnopqrstuv</yt:channelId>", $"<yt:channelId>{ChannelId}</yt:channelId>", StringComparison.Ordinal));

        Assert.Equal(ChannelId, feed?.ChannelId);
    }

    [Fact]
    public void Entries_with_a_bad_video_id_a_missing_date_or_a_repeated_id_are_skipped()
    {
        var xml = """
            <feed xmlns:yt="http://www.youtube.com/xml/schemas/2015" xmlns="http://www.w3.org/2005/Atom">
             <title>K</title>
             <entry><yt:videoId>short</yt:videoId><title>a</title><published>2026-12-10T15:00:00+00:00</published></entry>
             <entry><yt:videoId>CCCCCCCCCC3</yt:videoId><title>b</title></entry>
             <entry><yt:videoId>DDDDDDDDDD4</yt:videoId><title>c</title><published>2026-12-10T15:00:00+00:00</published></entry>
             <entry><yt:videoId>DDDDDDDDDD4</yt:videoId><title>c again</title><published>2026-12-11T15:00:00+00:00</published></entry>
             <entry><yt:videoId>EEEEEEEEEE5</yt:videoId><published>2026-12-10T15:00:00+00:00</published></entry>
            </feed>
            """;

        var feed = Parse(xml);

        Assert.Equal(["DDDDDDDDDD4:c", "EEEEEEEEEE5:EEEEEEEEEE5"], feed!.Entries.Select(e => $"{e.VideoId}:{e.Title}"));
    }

    [Fact]
    public void A_title_longer_than_the_column_is_clipped()
    {
        var feed = Parse(Recorded.Replace("Werkzeug Review", new string('x', YouTubeChannel.MaxTitleLength + 50), StringComparison.Ordinal));

        Assert.Equal(YouTubeChannel.MaxTitleLength, feed!.Entries[1].Title.Length);
    }

    [Fact]
    public void A_feed_without_entries_is_valid_and_empty()
    {
        var feed = Parse("""<feed xmlns="http://www.w3.org/2005/Atom"><title>Neu</title></feed>""");

        Assert.Equal(("Neu", 0), (feed!.Title, feed.Entries.Count));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html><body>Error 500</body></html>")]
    [InlineData("<feed xmlns=\"http://www.w3.org/2005/Atom\"><title>cut")]
    [InlineData("<rss><channel><title>Not Atom</title></channel></rss>")]
    [InlineData("<feed><title>no namespace</title></feed>")]
    public void Anything_but_an_atom_feed_is_malformed(string xml) => Assert.Null(Parse(xml));

    [Fact]
    public void A_document_type_definition_is_refused()
    {
        var xml = """
            <?xml version="1.0"?>
            <!DOCTYPE feed [<!ENTITY x SYSTEM "file:///etc/passwd">]>
            <feed xmlns="http://www.w3.org/2005/Atom"><title>&x;</title></feed>
            """;

        Assert.Null(Parse(xml));
    }

    [Fact]
    public void At_most_the_entry_limit_is_read()
    {
        var entries = string.Concat(Enumerable.Range(0, YouTubeFeedParser.MaxEntries + 5)
            .Select(i => $"<entry><yt:videoId>{i:D11}</yt:videoId><title>v</title><published>2026-12-10T15:00:00+00:00</published></entry>"));
        var feed = Parse($"""<feed xmlns:yt="http://www.youtube.com/xml/schemas/2015" xmlns="http://www.w3.org/2005/Atom"><title>K</title>{entries}</feed>""");

        Assert.Equal(YouTubeFeedParser.MaxEntries, feed!.Entries.Count);
    }
}
