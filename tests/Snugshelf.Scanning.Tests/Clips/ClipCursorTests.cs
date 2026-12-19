using System.Buffers.Text;
using System.Text;
using Snugshelf.Scanning.Clips;

namespace Snugshelf.Scanning.Tests.Clips;

/// <summary>Keyset cursor of <c>GET /clips</c>.</summary>
public sealed class ClipCursorTests
{
    [Theory]
    [InlineData("night | owl | spot")]
    [InlineData("fuellmaterial äöü 日本")]
    [InlineData("")]
    [InlineData("|")]
    public void Round_trip_keeps_sort_key_and_id(string sortKey)
    {
        var id = Guid.Parse("0193a7c4-1111-7000-8000-00000000abcd");

        var decoded = ClipCursor.Decode(new ClipCursor(sortKey, id).Encode());

        Assert.Equal(new ClipCursor(sortKey, id), decoded);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("!!!")]
    public void Undecodable_text_is_null(string? text) => Assert.Null(ClipCursor.Decode(text));

    [Theory]
    [InlineData("c2|key|0193a7c4111170008000000000000abc")]
    [InlineData("key|0193a7c4111170008000000000000abc")]
    [InlineData("c1|key|not-a-guid")]
    [InlineData("c1|0193a7c4111170008000000000000abc")]
    public void Wrong_prefix_or_id_is_null(string plain) =>
        Assert.Null(ClipCursor.Decode(Base64Url.EncodeToString(Encoding.UTF8.GetBytes(plain))));
}
