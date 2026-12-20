using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.LibraryTypes;

namespace Snugshelf.Addons.Abstractions.Notifications;

/// <summary>
/// Creates notifications of the addon's own kinds (contract 1.3.0), resolvable from the addon's provider. The host checks
/// the user's switch for the kind <c>&lt;addonId&gt;:&lt;kind&gt;</c>, inserts with the dedupe key and sends the client
/// event after the commit. A kind the addon did not register with <c>AddNotificationKind</c> is refused.
/// </summary>
public interface IAddonNotifications
{
    /// <summary><c>true</c> when a new row was created; <c>false</c> for a duplicate or a kind the user switched off.</summary>
    Task<bool> PublishAsync(AddonNotificationDraft draft, CancellationToken cancellationToken);
}

/// <summary>
/// A notification to create. <see cref="Kind"/> is local (the host stores <c>&lt;addonId&gt;:&lt;kind&gt;</c>);
/// <see cref="DedupeKey"/> is unique per user and kind: the same draft twice creates one row, a deleted row is never
/// revived. The targets decide visibility: a row whose item, library or catalogue title the user may not see is not
/// listed.
/// </summary>
public sealed record AddonNotificationDraft
{
    public AddonNotificationDraft(Guid userId, string kind, string dedupeKey, JsonObject? payload = null, Guid? targetItemId = null,
        Guid? targetLibraryId = null, AddonCatalogueTarget? targetCatalogue = null)
    {
        if (!AddonNames.IsValidLocalName(kind))
            throw new ArgumentException($"Notification kind '{kind}' does not match {AddonNames.LocalNamePattern}.", nameof(kind));
        ArgumentException.ThrowIfNullOrEmpty(dedupeKey);
        UserId = userId;
        Kind = kind;
        DedupeKey = dedupeKey;
        Payload = payload;
        TargetItemId = targetItemId;
        TargetLibraryId = targetLibraryId;
        TargetCatalogue = targetCatalogue;
    }

    public Guid UserId { get; }

    public string Kind { get; }

    public string DedupeKey { get; }

    public JsonObject? Payload { get; }

    public Guid? TargetItemId { get; }

    public Guid? TargetLibraryId { get; }

    public AddonCatalogueTarget? TargetCatalogue { get; }
}

/// <summary>A catalogue title as a target: its content kind and the catalogue id <c>&lt;provider&gt;:&lt;id&gt;</c> (<c>tmdb:12345</c>).</summary>
public sealed record AddonCatalogueTarget
{
    public AddonCatalogueTarget(KindContent content, string catalogueId)
    {
        if (!Enum.IsDefined(content))
            throw new ArgumentException($"Content kind {content} is unknown.", nameof(content));
        ArgumentException.ThrowIfNullOrEmpty(catalogueId);
        var colon = catalogueId.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || colon == catalogueId.Length - 1)
            throw new ArgumentException($"Catalogue id '{catalogueId}' is not '<provider>:<id>'.", nameof(catalogueId));
        Content = content;
        CatalogueId = catalogueId;
    }

    public KindContent Content { get; }

    public string CatalogueId { get; }
}

/// <summary>
/// Resolves the display of one notification kind at read time (registered with <c>AddNotificationKind</c>): the rows
/// keep ids and the payload only. Gets only rows of its kind that are visible to the viewer; a row left out of the answer
/// is not listed (its target is gone).
/// </summary>
public interface IAddonNotificationDetails
{
    Task<IReadOnlyDictionary<Guid, AddonNotificationDetail>> ResolveAsync(AddonViewer viewer, string language, IReadOnlyList<AddonNotificationRow> rows,
        CancellationToken cancellationToken);
}

/// <summary>One stored notification of the addon's kind as the details source gets it; <see cref="Kind"/> is local.</summary>
public sealed record AddonNotificationRow(
    Guid Id,
    string Kind,
    JsonObject Payload,
    DateTimeOffset CreatedAt,
    Guid? TargetItemId = null,
    Guid? TargetLibraryId = null,
    AddonCatalogueTarget? TargetCatalogue = null);

/// <summary>
/// The display of one row in the request language: the title (for example the item's title), string details (numbers
/// in invariant form, dates as <c>yyyy-MM-dd</c>) and the line clients show as it is.
/// </summary>
public sealed record AddonNotificationDetail
{
    public AddonNotificationDetail(string? title, IReadOnlyDictionary<string, string> details, string text)
    {
        ArgumentNullException.ThrowIfNull(details);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        Title = title;
        Details = details;
        Text = text;
    }

    public string? Title { get; }

    public IReadOnlyDictionary<string, string> Details { get; }

    public string Text { get; }
}
