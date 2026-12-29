using Snugshelf.Addons.Abstractions.Http;

namespace Snugshelf.Addons.YouTube.Tests;

public sealed class YouTubeResultTests
{
    [Fact]
    public void A_failure_becomes_the_problem_with_its_text_variant_and_arguments_also_for_another_type()
    {
        var result = YouTubeResult<string>.Fail(400, YouTubeErrors.CursorInvalid, "limit", ("max", 100)).As<int>();

        var problem = Assert.IsType<AddonProblemResult>(result.ToAddonResult());

        Assert.Equal((false, "youtube.cursor_invalid", 400, "limit", null), (result.IsOk, problem.Code, problem.StatusCode, problem.Variant, problem.Detail));
        Assert.Equal(new Dictionary<string, object?> { ["max"] = 100 }, problem.Arguments);
    }

    [Fact]
    public void A_failure_without_arguments_passes_none() =>
        Assert.Null(Assert.IsType<AddonProblemResult>(YouTubeResult<string>.Fail(409, YouTubeErrors.NotLinked).ToAddonResult()).Arguments);

    [Fact]
    public void A_value_becomes_json_and_null_becomes_204()
    {
        var value = Assert.IsType<AddonJsonResult>(YouTubeResult<string>.Ok("a").ToAddonResult());

        Assert.Equal(("a", 200), (value.Value, value.StatusCode));
        Assert.Equal(204, Assert.IsType<AddonStatusResult>(YouTubeResult<string?>.Ok(null).ToAddonResult()).StatusCode);
    }
}
