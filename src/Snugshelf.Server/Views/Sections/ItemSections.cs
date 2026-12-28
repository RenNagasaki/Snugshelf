using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Similar;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Settings;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Routes.Items;

namespace Snugshelf.Server.Views.Sections;

/// <summary>
/// The contract's item sections (contract 1.7.0) for built-in views and addons: opens an <see cref="ItemPage"/> over the
/// typed request the dispatch attached, so a request made or changed by an addon opens nothing.
/// </summary>
public sealed class ItemSections(ItemPageServices services) : IItemSections
{
    public Task<IItemPage?> OpenAsync(AddonViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult<IItemPage?>(ViewDispatch.ItemOf(request) is { } item ? new ItemPage(services, item, cancellationToken) : null);
    }
}

/// <summary>What an <see cref="ItemPage"/> reads from.</summary>
public sealed record ItemPageServices(
    IDbContextFactory<SnugshelfDbContext> Contexts,
    ItemService Items,
    ItemExtrasService Extras,
    SimilarItemsService Similar,
    ServerSettingsService Settings,
    SocialSections Social,
    ViewModels Models,
    IServerTexts Texts,
    ILabelFormatter Labels,
    SettingsLoadResult Loaded,
    IItemKinds Kinds,
    TimeProvider Time);
