namespace Snugshelf.Data.Addons;

/// <summary>
/// An addon's code threw inside a core operation (store callback, merge policy, export part, store upgrade). It rolls the
/// core operation back; the host answers 409 <c>addon.failed</c>, the purge jobs fail with that code.
/// </summary>
public sealed class AddonFailureException : Exception
{
    public AddonFailureException(string addonId, Exception innerException)
        : base($"Addon {addonId} failed: {innerException?.Message}", innerException)
    {
        ArgumentException.ThrowIfNullOrEmpty(addonId);
        ArgumentNullException.ThrowIfNull(innerException);
        AddonId = addonId;
    }

    public string AddonId { get; }

    /// <summary>
    /// Runs one addon's code and names the addon when it throws. Cancellation of the core operation and an already
    /// wrapped failure pass through unchanged.
    /// </summary>
    public static async Task<T> GuardAsync<T>(string addonId, Func<Task<T>> run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        try
        {
            return await run().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (AddonFailureException)
        {
            throw;
        }
#pragma warning disable CA1031 // Every exception of addon code becomes a failure that names the addon.
        catch (Exception e)
#pragma warning restore CA1031
        {
            throw new AddonFailureException(addonId, e);
        }
    }

    public static Task GuardAsync(string addonId, Func<Task> run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        return GuardAsync(addonId, async () =>
        {
            await run().ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }
}
