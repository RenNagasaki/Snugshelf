namespace Snugshelf.Addons.Abstractions.Items;

/// <summary>
/// Whose view a query takes. The host applies that user's library access and age rules (<c>VisibleItemsFor</c>);
/// <see cref="IsAdmin"/> <c>false</c> gives a database admin the view of a non-admin principal (an API key, D138).
/// </summary>
public sealed record AddonViewer(Guid UserId, bool IsAdmin);
