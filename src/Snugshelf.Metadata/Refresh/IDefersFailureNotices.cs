using Snugshelf.Addons.Abstractions.Metadata;

namespace Snugshelf.Metadata.Refresh;

/// <summary>
/// A metadata provider whose host reports failures with a notice (an addon's). File providers run in the write pass of the
/// refresh too, where a notice would wait for the lock of that very transaction and be lost on SQLite (D177 (13)).
/// </summary>
public interface IDefersFailureNotices
{
    /// <summary>The same provider for calls inside an open transaction: failure notices go to <paramref name="afterTransaction"/>.</summary>
    IMetadataProvider InTransaction(ICollection<Action> afterTransaction);
}
