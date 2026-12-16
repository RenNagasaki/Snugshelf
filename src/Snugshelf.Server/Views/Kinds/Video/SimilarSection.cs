using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Metadata.Similar;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Kinds.Video;

/// <summary>
/// The similar titles of a movie (VIEWS.md 8.2): a <c>hubRow</c> of item cards over <c>getSimilarItems</c>, left out when
/// the operation answers no title, an error or TMDB is unavailable.
/// </summary>
public sealed class SimilarSection(SimilarItemsService similar, ViewModels models, IServerTexts texts)
{
    public const string Id = "similar";

    internal async Task<ViewSection?> BuildAsync(ViewRequest request, Guid itemId, CancellationToken cancellationToken)
    {
        if ((await similar.GetAsync(request.Viewer, itemId, cancellationToken).ConfigureAwait(false)).Value is not { Count: > 0 } cards)
            return null;
        return ViewBlocks.Section(
            Id,
            ViewBlocks.ListOf("hubRow", ViewBlocks.ItemCard()),
            title: texts.Format(request.Language, TextKeys.ViewItemsSimilar),
            data: models.List("ItemCard", cards, SourceLink.For("getSimilarItems", $"items/{itemId}/similar")),
            staleOn: [ClientEventTypes.LibraryChanged, ClientEventTypes.ItemState]);
    }
}
