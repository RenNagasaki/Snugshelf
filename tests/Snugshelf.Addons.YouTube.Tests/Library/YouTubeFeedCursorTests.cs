namespace Snugshelf.Addons.YouTube.Tests;

public sealed class YouTubeFeedCursorTests
{
    [Fact]
    public void A_cursor_survives_the_round_trip_in_characters_a_url_keeps()
    {
        var cursor = new YouTubeFeedCursor(new DateTimeOffset(2026, 12, 16, 14, 0, 0, TimeSpan.FromHours(2)), "-_-_-_-_-_-");

        var text = cursor.Encode();

        Assert.Equal("CN9bbBxXoAAtXy1fLV8tXy1fLQ", text);
        Assert.Equal(new YouTubeFeedCursor(LibraryFixture.Noon, "-_-_-_-_-_-"), YouTubeFeedCursor.Decode(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("not base64!")]
    [InlineData("CN9bbBxXoAA")]
    [InlineData("CN9bbBxXoAB2aWQ")]
    [InlineData("__________92aWQwMDAwMDAwMg")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void Anything_else_is_no_cursor(string text) => Assert.Null(YouTubeFeedCursor.Decode(text));
}
