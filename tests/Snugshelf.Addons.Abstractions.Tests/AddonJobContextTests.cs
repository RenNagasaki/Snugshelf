using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Jobs;

namespace Snugshelf.Addons.Abstractions.Tests;

public sealed class AddonJobContextTests
{
    private sealed class Context : IAddonJobContext
    {
        public Guid JobId => Guid.Empty;

        public JsonElement Parameters => default;

        public void ReportProgress(int done, int total)
        {
        }

        public void SetResult(JsonObject result)
        {
        }
    }

    [Fact]
    public void Fail_throws_the_failure_with_its_code()
    {
        IAddonJobContext context = new Context();

        var failure = Assert.Throws<AddonJobFailedException>(() => context.Fail("feed_gone"));

        Assert.Equal("feed_gone", failure.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void A_failure_needs_a_code(string code) => Assert.Throws<ArgumentException>(() => new AddonJobFailedException(code));
}
