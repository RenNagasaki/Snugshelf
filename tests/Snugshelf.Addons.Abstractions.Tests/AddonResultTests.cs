using Snugshelf.Addons.Abstractions.Http;

namespace Snugshelf.Addons.Abstractions.Tests;

public sealed class AddonResultTests
{
    [Fact]
    public void Json_keeps_value_and_status()
    {
        var value = new { Id = 1 };

        var result = Assert.IsType<AddonJsonResult>(AddonResult.Json(value, 201));

        Assert.Equal(((object)value, 201), (result.Value, result.StatusCode));
    }

    [Fact]
    public void No_content_is_204() => Assert.Equal(204, Assert.IsType<AddonStatusResult>(AddonResult.NoContent()).StatusCode);

    [Theory]
    [InlineData(99)]
    [InlineData(600)]
    public void Status_refuses_codes_outside_http(int status) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => AddonResult.Status(status));

    [Fact]
    public void Problem_keeps_the_local_code()
    {
        var result = Assert.IsType<AddonProblemResult>(AddonResult.Problem("feed_unknown", 404, "No such feed."));

        Assert.Equal(("feed_unknown", 404, "No such feed."), (result.Code, result.StatusCode, result.Detail));
    }

    [Theory]
    [InlineData(399)]
    [InlineData(600)]
    [InlineData(200)]
    public void Problem_refuses_a_status_that_is_no_error(int status) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => AddonResult.Problem("bad", status));

    [Theory]
    [InlineData("")]
    [InlineData("bad code")]
    [InlineData("bad\tcode")]
    public void Problem_refuses_an_empty_or_spaced_code(string code) =>
        Assert.Throws<ArgumentException>(() => AddonResult.Problem(code, 400));

    [Fact]
    public void Problem_with_a_text_keeps_variant_and_a_copy_of_the_arguments()
    {
        var arguments = new Dictionary<string, object?> { ["max"] = 604800 };

        var result = Assert.IsType<AddonProblemResult>(AddonResult.Problem("state_invalid", 400, "position", arguments));
        arguments["max"] = 1;

        Assert.Equal(("state_invalid", 400, (string?)null, "position"), (result.Code, result.StatusCode, result.Detail, result.Variant));
        Assert.Equal([KeyValuePair.Create("max", (object?)604800)], result.Arguments!);
    }

    [Fact]
    public void Problem_with_a_detail_has_no_variant_and_no_arguments()
    {
        var result = Assert.IsType<AddonProblemResult>(AddonResult.Problem("feed_unknown", 404, "No such feed."));

        Assert.Equal(((string?)null, (IReadOnlyDictionary<string, object?>?)null), (result.Variant, result.Arguments));
    }

    [Theory]
    [InlineData("")]
    [InlineData("two words")]
    public void Problem_refuses_an_empty_or_spaced_variant(string variant) =>
        Assert.Equal("variant", Assert.Throws<ArgumentException>(() => AddonResult.Problem("bad", 400, variant, null)).ParamName);

    [Fact]
    public void Problem_with_a_text_refuses_a_status_that_is_no_error() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => AddonResult.Problem("bad", 302, "position", null));

    [Theory]
    [InlineData("/")]
    [InlineData("/account/youtube")]
    [InlineData("/account/youtube?linkError=youtube.oauth_state_invalid&u=https%3A%2F%2Fexample.org")]
    public void Redirect_keeps_a_path_of_this_server(string path) =>
        Assert.Equal(path, Assert.IsType<AddonRedirectResult>(AddonResult.Redirect(path)).Path);

    [Theory]
    [InlineData("")]
    [InlineData("account")]
    [InlineData("//host")]
    [InlineData("https://host")]
    [InlineData("/\\host")]
    [InlineData("\\host")]
    [InlineData("/a//b")]
    [InlineData("/a\r\nSet-Cookie: x=1")]
    [InlineData("/a\nb")]
    [InlineData("/\t/host")]
    [InlineData("/a\u0000")]
    [InlineData("/a\u007f")]
    [InlineData("/a\u0085")]
    public void Redirect_refuses_anything_but_a_path_of_this_server(string path) =>
        Assert.Equal("path", Assert.Throws<ArgumentException>(() => AddonResult.Redirect(path)).ParamName);

    [Fact]
    public void Redirect_refuses_null() => Assert.Throws<ArgumentNullException>(() => AddonResult.Redirect(null!));

    [Fact]
    public void Store_limit_is_its_own_result() => Assert.IsType<AddonStoreLimitResult>(AddonResult.StoreLimit());

    [Fact]
    public void Image_keeps_stream_type_and_etag_inputs()
    {
        using var stream = new MemoryStream([1, 2, 3]);

        var result = Assert.IsType<AddonImageResult>(AddonResult.Image(stream, "image/png", ["poster", "v2"]));

        Assert.Equal((stream, "image/png", "poster|v2"), (result.Content, result.ContentType, string.Join('|', result.EtagInputs)));
    }

    [Fact]
    public void Image_refuses_no_etag_input()
    {
        using var stream = new MemoryStream();

        Assert.Throws<ArgumentException>(() => AddonResult.Image(stream, "image/png", []));
    }
}
