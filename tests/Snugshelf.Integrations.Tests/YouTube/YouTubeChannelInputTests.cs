using Snugshelf.Integrations.YouTube;

namespace Snugshelf.Integrations.Tests.YouTube;

/// <summary>Follow input (D155 (q)): channel URLs and ids always, handles as handles, everything else refused.</summary>
public sealed class YouTubeChannelInputTests
{
    private const string Id = "UCabcdefghijklmnopqrstuv";

    [Theory]
    [InlineData(Id)]
    [InlineData("  " + Id + "  ")]
    [InlineData("https://www.youtube.com/channel/" + Id)]
    [InlineData("https://youtube.com/channel/" + Id + "/videos")]
    [InlineData("http://m.youtube.com/channel/" + Id + "?si=x")]
    [InlineData("www.youtube.com/channel/" + Id)]
    [InlineData("HTTPS://WWW.YOUTUBE.COM/channel/" + Id)]
    public void Channel_ids_and_channel_urls_give_the_id(string input) =>
        Assert.Equal(new YouTubeChannelRef.Id(Id), YouTubeChannelInput.Parse(input));

    [Theory]
    [InlineData("@SomeCreator", "@SomeCreator")]
    [InlineData("https://www.youtube.com/@some.creator_1/featured", "@some.creator_1")]
    [InlineData("youtube.com/@Kanal-Name", "@Kanal-Name")]
    [InlineData("https://www.youtube.com/@%C3%BCber", "@über")]
    public void Handles_and_handle_urls_give_the_handle(string input, string handle) =>
        Assert.Equal(new YouTubeChannelRef.Handle(handle), YouTubeChannelInput.Parse(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("UCshort")]
    [InlineData("UCabcdefghijklmnopqrstuvw")]
    [InlineData("somecreator")]
    [InlineData("@ab")]
    [InlineData("@" + "abcdefghijklmnopqrstuvwxyz12345")]
    [InlineData("@bad/handle")]
    [InlineData("https://www.youtube.com/c/legacyname")]
    [InlineData("https://www.youtube.com/user/legacyname")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/channel/notanid")]
    [InlineData("https://evil.example/channel/" + Id)]
    [InlineData("https://youtube.com.example/channel/" + Id)]
    [InlineData("ftp://www.youtube.com/channel/" + Id)]
    [InlineData("javascript:alert(1)")]
    public void Anything_else_is_refused(string? input) => Assert.Null(YouTubeChannelInput.Parse(input));

    [Fact]
    public void Input_longer_than_the_limit_is_refused()
    {
        var input = "https://www.youtube.com/channel/" + Id + "?" + new string('x', YouTubeChannelInput.MaxInputLength);

        Assert.Null(YouTubeChannelInput.Parse(input));
    }

    [Theory]
    [InlineData("dQw4w9WgXcQ", true)]
    [InlineData("a-b_c1234XY", true)]
    [InlineData("dQw4w9WgXc", false)]
    [InlineData("dQw4w9WgXcQQ", false)]
    [InlineData("dQw4w9WgX.Q", false)]
    [InlineData(null, false)]
    public void Video_ids_are_eleven_url_safe_characters(string? value, bool valid) => Assert.Equal(valid, YouTubeChannelInput.IsVideoId(value));
}
