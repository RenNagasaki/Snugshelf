namespace Snugshelf.Addons.Abstractions.Jobs;

/// <summary>
/// Runs one addon job kind (ADDONS.md 3 "Jobs", registered with <c>AddJob</c>). Long or deleting work is a job (D54).
/// Resolved from the addon's services in a scope per run.
/// </summary>
public interface IAddonJobHandler
{
    /// <summary>
    /// Runs the job. Returning ends it as succeeded; <see cref="AddonJobFailedException"/> ends it as failed with its code;
    /// any other exception ends it as failed with a generic code.
    /// </summary>
    Task RunAsync(IAddonJobContext context, CancellationToken cancellationToken);
}
