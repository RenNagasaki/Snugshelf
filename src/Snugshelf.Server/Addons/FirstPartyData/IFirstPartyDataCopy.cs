using Snugshelf.Data;

namespace Snugshelf.Server.Addons.FirstPartyData;

/// <summary>
/// Moves data the server itself stored before into the store of a first-party addon, at most one per addon id. The loader
/// runs it as the store upgrade from version 0 to <see cref="LayoutVersion"/>, after <c>Configure</c> and before the
/// addon's own upgrade, so the stored version marks it as done.
/// </summary>
public interface IFirstPartyDataCopy
{
    string AddonId { get; }

    /// <summary>The store schema version of the rows it writes, at least 1 and never raised: a later version is the addon's own upgrade.</summary>
    int LayoutVersion { get; }

    /// <summary>Works only on <paramref name="db"/> and its open transaction; an exception rolls everything back.</summary>
    Task CopyAsync(SnugshelfDbContext db, CancellationToken cancellationToken);
}
