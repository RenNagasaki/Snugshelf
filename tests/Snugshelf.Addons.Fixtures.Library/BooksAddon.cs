using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Notifications;
using Snugshelf.Addons.Abstractions.Texts;
using Snugshelf.Addons.Abstractions.ViewContributions;

namespace Snugshelf.Addons.Fixtures.Library;

/// <summary>
/// One contribution of every registration of contract 1.3.0 and the providers of 1.4.0 (<c>bookdb</c> as metadata and
/// catalogue provider, the default provider of <c>books</c>): the library type <c>books</c>, item views of
/// <c>book</c> and <c>booklet</c>, the library view with the tab <c>authors</c>, the routes <c>stats</c> and <c>fail</c>,
/// a section in every slot (plus an admin-only one), the navigation entry <c>stats</c>, the settings tab <c>books</c>,
/// the notification kind <c>new-book</c>, translations de/en and named endpoints.
/// </summary>
public sealed class BooksAddon : IAddon
{
    public const string Id = "org.example.books";
    public const string NewBook = "new-book";
    public const string AuthorsTab = "authors";
    public const string Navigation = "stats";
    public const string SettingsTab = "books";

    public void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.AddLibraryType<BooksLibraryType>(BooksLibraryType.Name);
        builder.AddItemView<BookItemView>(BooksKinds.Book, BooksKinds.Booklet);
        builder.AddLibraryView<BooksLibraryView>(BooksLibraryType.Name);
        builder.AddLibraryTab<AuthorsTab>(BooksLibraryType.Name, AuthorsTab);
        builder.AddViewRoute<StatsRoute>(StatsRoute.Route);
        builder.AddViewRoute<FailRoute>(FailRoute.Route);
        builder.AddSlotSection<BooksSlotSections>(ViewSlots.ItemAfterHeader, BooksSlotSections.About);
        builder.AddSlotSection<BooksSlotSections>(ViewSlots.ItemAfterActions, BooksSlotSections.Shelf);
        builder.AddSlotSection<BooksSlotSections>(ViewSlots.ItemAfterChildren, BooksSlotSections.Related);
        builder.AddSlotSection<BooksSlotSections>(ViewSlots.ItemEnd, BooksSlotSections.Notes);
        builder.AddSlotSection<BooksSlotSections>(ViewSlots.ItemEnd, BooksSlotSections.Admin);
        builder.AddSlotSection<BooksSlotSections>(ViewSlots.SearchResults, BooksSlotSections.Search);
        builder.AddNavigationEntry<StatsRoute>(Navigation);
        builder.AddSettingsTab<BooksSettingsTab>(SettingsTab);
        builder.AddNotificationKind<NewBookDetails>(NewBook);
        builder.AddMetadataProvider<BookDbMetadataProvider>(BookDb.ProviderId);
        builder.Services.AddSingleton<BookDbListCalls>();
        builder.AddCatalogueProvider<BookDbCatalogueProvider>(BookDb.ProviderId);

        BooksEndpoints.Map(builder);
    }
}

/// <summary>The display of <c>new-book</c>: the payload's title and the line from the translations.</summary>
public sealed class NewBookDetails(IAddonTexts texts) : IAddonNotificationDetails
{
    public Task<IReadOnlyDictionary<Guid, AddonNotificationDetail>> ResolveAsync(AddonViewer viewer, string language, IReadOnlyList<AddonNotificationRow> rows,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var details = new Dictionary<Guid, AddonNotificationDetail>();
        foreach (var row in rows)
        {
            var title = row.Payload["title"]?.GetValue<string>() ?? "";
            details[row.Id] = new AddonNotificationDetail(title,
                new Dictionary<string, string> { ["created"] = row.CreatedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
                texts.Format(language, "notifications.new-book", new Dictionary<string, object?> { ["title"] = title }));
        }
        return Task.FromResult<IReadOnlyDictionary<Guid, AddonNotificationDetail>>(details);
    }
}
