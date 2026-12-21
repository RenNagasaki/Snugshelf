using Snugshelf.Core.Catalogue;
using Snugshelf.Server.Addons;

namespace Snugshelf.Server.Tests.Addons;

public sealed class CatalogueErrorCodeTests
{
    [Fact]
    public void Catalogue_feature_code_equals_the_addon_feature_code()
    {
        Assert.Equal("feature.unavailable", CatalogueErrors.FeatureUnavailable);
        Assert.Equal(AddonErrors.FeatureUnavailable, CatalogueErrors.FeatureUnavailable);
    }
}
