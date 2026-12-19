using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.Core.Requests;

/// <summary>
/// The (content kind, quality) of a request as the neutral target table stores it: the key of the default target per
/// kind and quality (D145) and the fit of a chosen target.
/// </summary>
public static class RequestTargetKeys
{
    public static string ContentKindOf(DiscoverKind kind) => ExternalContentKinds.ToKey(kind.ToContentKind());

    public static string QualityOf(bool is4K) => is4K ? ExternalQuality.Uhd : ExternalQuality.Standard;

    public static bool Fits(ExternalServiceTarget target, DiscoverKind kind, bool is4K)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.ContentKind == ContentKindOf(kind) && target.Quality == QualityOf(is4K);
    }
}
