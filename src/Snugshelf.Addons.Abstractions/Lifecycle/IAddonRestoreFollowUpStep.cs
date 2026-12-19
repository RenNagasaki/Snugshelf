using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Abstractions.Lifecycle;

/// <summary>What a restore follow-up step sees: the restore marker's data and the store bound to the follow-up transaction.</summary>
public sealed record AddonRestoreContext(DateTimeOffset ArchivedAt, bool KeepLogins, DateTimeOffset Now, IAddonStore Store);

/// <summary>
/// Part of the follow-up after a database restore (start step 9, D52, D63), registered with
/// <c>AddRestoreFollowUpStep</c>. Runs once per processed restore marker: in step 9 when the addon is loaded, otherwise
/// right after its next load.
/// </summary>
public interface IAddonRestoreFollowUpStep
{
    /// <summary>Local name (rule of <see cref="AddonNames"/>), the key of the count in the restore audit.</summary>
    string Name { get; }

    /// <summary>Returns the number of affected rows for the audit.</summary>
    Task<int> RunAsync(AddonRestoreContext context, CancellationToken cancellationToken);
}
