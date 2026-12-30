using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.Core.Tests.Integrations;

public sealed class ExternalContentKindsTests
{
    [Fact]
    public void Content_kinds_are_stored_lowercase()
    {
        Assert.Equal(("movie", "series"), (ExternalContentKinds.ToKey(ContentKind.Movie), ExternalContentKinds.ToKey(ContentKind.Series)));
        Assert.Equal((true, ContentKind.Series), (ExternalContentKinds.TryParse("series", out var kind), kind));
        Assert.False(ExternalContentKinds.TryParse("show", out _));
    }
}
