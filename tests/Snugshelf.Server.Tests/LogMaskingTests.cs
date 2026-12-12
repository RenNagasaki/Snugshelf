using Serilog.Events;
using Serilog.Parsing;
using Snugshelf.Server.Logging;

namespace Snugshelf.Server.Tests;

public sealed class LogMaskingTests
{
    [Theory]
    [InlineData("/files/1?st=abc", "/files/1?st=***")]
    [InlineData("/files/1?x=1&st=abc&y=2", "/files/1?x=1&st=***&y=2")]
    [InlineData("?token=abc", "?token=***")]
    [InlineData("?TOKEN=abc", "?TOKEN=***")]
    [InlineData("/a%3Fst%3Dabc", "/a%3Fst%3D***")]
    [InlineData("http://h/api/v1/stream/sid/tok/master.m3u8?st=x", "http://h/api/v1/stream/sid/***/master.m3u8?st=***")]
    [InlineData("/prefix/api/v1/stream/sid/tok/seg_1.m4s", "/prefix/api/v1/stream/sid/***/seg_1.m4s")]
    [InlineData("/api/v1/stream/sid", "/api/v1/stream/sid")]
    [InlineData("?first=1&stx=keep&atoken=keep", "?first=1&stx=keep&atoken=keep")]
    [InlineData("", "")]
    [InlineData("/api/v1/live/cid/l1.vid.kid.mac/720p/live.m3u8", "/api/v1/live/cid/***/720p/live.m3u8")]
    [InlineData("http://h/api/v1/live/cid/l1.vid.kid.mac/720p/0123abcd/init.mp4", "http://h/api/v1/live/cid/***/720p/0123abcd/init.mp4")]
    [InlineData("/prefix/api/v1/live/cid/l1.vid.kid.mac/1080p/seg/42.m4s", "/prefix/api/v1/live/cid/***/1080p/seg/42.m4s")]
    [InlineData("/api/v1/live/cid/l1.vid.kid.mac/shift/0a1b2c3d4e5f/live.m3u8", "/api/v1/live/cid/***/shift/0a1b2c3d4e5f/live.m3u8")]
    [InlineData("/api/v1/live/cid/l1.vid.kid.mac/shift/0a1b2c3d4e5f/0123abcd/init.mp4", "/api/v1/live/cid/***/shift/0a1b2c3d4e5f/0123abcd/init.mp4")]
    [InlineData("/api/v1/live/cid/l1.vid.kid.mac/shift/0a1b2c3d4e5f/seg/7.m4s", "/api/v1/live/cid/***/shift/0a1b2c3d4e5f/seg/7.m4s")]
    [InlineData("GET /api/v1/live/cid/l1.vid.kid.mac responded 401", "GET /api/v1/live/cid/*** responded 401")]
    [InlineData("/api/v1/live/cid/viewers/vid/progress", "/api/v1/live/cid/viewers/vid/progress")]
    [InlineData("/api/v1/live/cid/viewers/vid/timeshift", "/api/v1/live/cid/viewers/vid/timeshift")]
    [InlineData("/api/v1/live/cid/viewers/vid", "/api/v1/live/cid/viewers/vid")]
    [InlineData("/api/v1/live/cid", "/api/v1/live/cid")]
    public void Masks_tokens(string input, string expected) => Assert.Equal(expected, LogMasking.Apply(input));

    private const string Key = "snk1_AAAAAAAAAAAAAAAAAAAAb-_9zzzzzzzzzzzzzzzzzzz";

    [Theory]
    [InlineData("/api/v1/iptv/playlist.m3u?key=" + Key + "&x=1", "/api/v1/iptv/playlist.m3u?key=snk1_***&x=1")]
    [InlineData("/api/v1/iptv/" + Key + "/playlist.m3u", "/api/v1/iptv/snk1_***/playlist.m3u")]
    [InlineData("Bearer " + Key, "Bearer snk1_***")]
    [InlineData("key " + Key + "x and " + Key, "key snk1_*** and snk1_***")]
    [InlineData("snk1_tooShort", "snk1_tooShort")]
    public void Masks_api_keys_anywhere(string input, string expected) => Assert.Equal(expected, LogMasking.Apply(input));

    [Theory]
    [InlineData("/api/v1/iptv/channels.m3u?api_key=" + Key, "/api/v1/iptv/channels.m3u?api_key=***")]
    [InlineData("/api/v1/iptv/guide.xml?x=1&api_key=" + Key + "&y=2", "/api/v1/iptv/guide.xml?x=1&api_key=***&y=2")]
    [InlineData("/api/v1/iptv/channels.m3u?api_key=0123456789&v=abc", "/api/v1/iptv/channels.m3u?api_key=***&v=abc")]
    [InlineData("GET /api/v1/iptv/guide.xml?API_KEY=0123456789 responded 401", "GET /api/v1/iptv/guide.xml?API_KEY=*** responded 401")]
    [InlineData("/a%3Fapi_key%3D0123456789", "/a%3Fapi_key%3D***")]
    [InlineData("?api_key=", "?api_key=***")]
    [InlineData("?xapi_key=keep&api_keys=keep", "?xapi_key=keep&api_keys=keep")]
    public void Masks_the_whole_api_key_query_value(string input, string expected) =>
        Assert.Equal(expected, LogMasking.Apply(input));

    [Theory]
    [InlineData("GET /api/v1/youtube/oauth/callback?state=s3cr3tState&code=4/0Abc-def responded 302",
        "GET /api/v1/youtube/oauth/callback?state=***&code=*** responded 302")]
    [InlineData("/api/v1/youtube/oauth/callback?code=4%2F0Abc&scope=https://www.googleapis.com/auth/youtube.readonly&state=xyz",
        "/api/v1/youtube/oauth/callback?code=***&scope=https://www.googleapis.com/auth/youtube.readonly&state=***")]
    [InlineData("code=abc&client_secret=topsecret&code_verifier=v3rifier", "code=abc&client_secret=***&code_verifier=***")]
    [InlineData("https://h/cb?error=access_denied&state=xyz", "https://h/cb?error=access_denied&state=***")]
    [InlineData("?access_token=ya29.tok&refresh_token=1//r", "?access_token=***&refresh_token=***")]
    [InlineData("?statement=keep&xcode=keep", "?statement=keep&xcode=keep")]
    public void Masks_the_oauth_query_values(string input, string expected) =>
        Assert.Equal(expected, LogMasking.Apply(input));

    [Theory]
    [InlineData("key AIzaSyTestKey00000000000000000000000000 rejected", "key *** rejected")]
    [InlineData("secret GOCSPX-AbC_dEf-123 stored", "secret *** stored")]
    [InlineData("Authorization: Bearer ya29.a0AfB_byC-12.xyz", "Authorization: Bearer ***")]
    [InlineData("AIzaShort stays", "AIzaShort stays")]
    public void Masks_google_keys_secrets_and_access_tokens_anywhere(string input, string expected) =>
        Assert.Equal(expected, LogMasking.Apply(input));

    [Fact]
    public void Enricher_masks_nested_properties()
    {
        var evt = new LogEvent(
            DateTimeOffset.UtcNow,
            LogEventLevel.Information,
            null,
            new MessageTemplateParser().Parse("{Url} {List} {Obj}"),
            [
                new LogEventProperty("Url", new ScalarValue(new Uri("http://h/x?st=SECRET"))),
                new LogEventProperty("List", new SequenceValue([new ScalarValue("?token=SECRET")])),
                new LogEventProperty("Obj", new StructureValue([new LogEventProperty("Path", new ScalarValue("/stream/s/SECRET/m"))])),
            ]);

        new MaskingEnricher().Enrich(evt, null!);

        var rendered = evt.RenderMessage(System.Globalization.CultureInfo.InvariantCulture);
        Assert.DoesNotContain("SECRET", rendered, StringComparison.Ordinal);
        Assert.Contains("***", rendered, StringComparison.Ordinal);
    }
}
