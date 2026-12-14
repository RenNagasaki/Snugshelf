namespace Snugshelf.Addons.Abstractions.Items;

/// <summary>An item as addons read it. <see cref="Kind"/> is the item kind string (<c>movie</c>, <c>episode</c>, ...).</summary>
public sealed record ItemSummary(Guid Id, Guid LibraryId, string Kind, string Title, int? Year, IReadOnlyList<Guid> ImageIds);

/// <summary>A library as addons read it. <see cref="Type"/> is the library type name.</summary>
public sealed record LibrarySummary(Guid Id, string Name, string Type);

/// <summary>A page of items in the query's order; <see cref="Total"/> counts every visible match.</summary>
public sealed record ItemSummaryPage(IReadOnlyList<ItemSummary> Items, int Total);
