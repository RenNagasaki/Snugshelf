using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Server.Views.Resolution;

/// <summary>
/// Applies labels, <c>view</c>, the store policy and the admin field rule to the data of one section (VIEWS.md 4.4,
/// 6.4). Returns a new <see cref="SectionData"/> with deep-cloned entries and never changes its input, so the
/// resolver stays pure.
/// </summary>
public interface IDocumentDataTransform
{
    SectionData Apply(SectionData data, ResolveContext context);
}
