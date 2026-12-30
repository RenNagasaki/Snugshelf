using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// One call into an addon's metadata or catalogue provider (contract 1.4.0, D169 (6)): a fresh addon scope per call, a
/// time limit on the injected clock that also ends a provider ignoring its token, and <see cref="AddonFailureGuard"/>.
/// <see cref="ProviderUnavailableException"/> passes without a report; any other failure or the time limit is reported
/// (<c>addon.handler_failed</c>) and surfaces as <see cref="ProviderUnavailableException"/>, so a consumer treats both
/// as an outage. Cancellation of the caller's token passes. Inside an open core transaction the caller passes a
/// collection that takes the notice of the failure and runs it once the transaction ended (D177 (13)).
/// </summary>
public sealed class AddonProviderCalls(AddonFailureGuard guard, TimeProvider time)
{
    public Task<T> CallAsync<TProvider, T>(LoadedAddon addon, Type providerType, string what, TimeSpan timeout,
        Func<TProvider, CancellationToken, Task<T>> call, CancellationToken cancellationToken)
        where TProvider : class =>
        CallAsync(addon, providerType, what, timeout, call, null, cancellationToken);

    public async Task<T> CallAsync<TProvider, T>(LoadedAddon addon, Type providerType, string what, TimeSpan timeout,
        Func<TProvider, CancellationToken, Task<T>> call, ICollection<Action>? afterTransaction, CancellationToken cancellationToken)
        where TProvider : class
    {
        ArgumentNullException.ThrowIfNull(addon);
        ArgumentNullException.ThrowIfNull(call);
        try
        {
            using var limit = new CancellationTokenSource(timeout, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
            await using var scope = addon.Services.CreateAsyncScope();
            var provider = (TProvider)scope.ServiceProvider.GetRequiredService(providerType);
            return await call(provider, linked.Token).WaitAsync(timeout, time, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (ProviderUnavailableException)
        {
            throw;
        }
#pragma warning disable CA1031 // Addon code never stops the core; the failure becomes an outage of the provider.
        catch (Exception e)
#pragma warning restore CA1031
        {
            if (afterTransaction is null)
                guard.Report(addon.Id, what, e);
            else if (await guard.RunInTransactionAsync(addon.Id, what, () => Task.FromException(e), CancellationToken.None).ConfigureAwait(false) is { } notice)
                afterTransaction.Add(notice.Committed);
            throw new ProviderUnavailableException($"Addon {addon.Id} failed in {what}.", e);
        }
    }

    /// <summary>A synchronous member (<c>IsActive</c>, a key rule); a throw is reported and answered with <paramref name="fallback"/>.</summary>
    public T Run<TProvider, T>(LoadedAddon addon, Type providerType, string what, Func<TProvider, T> read, T fallback)
        where TProvider : class
    {
        ArgumentNullException.ThrowIfNull(addon);
        ArgumentNullException.ThrowIfNull(read);
        return guard.Run(addon.Id, what, () =>
        {
            using var scope = addon.Services.CreateScope();
            return read((TProvider)scope.ServiceProvider.GetRequiredService(providerType));
        }, _ => fallback);
    }
}

/// <summary>The images of an addon provider through <see cref="AddonProviderCalls"/>: sizes and photo size read at load, every fetch guarded.</summary>
internal sealed class GuardedProviderImages(IReadOnlyList<string> sizes, string? photoSize, Func<string, string, CancellationToken, Task<byte[]?>> fetch)
    : IProviderImages
{
    public IReadOnlyList<string> Sizes { get; } = sizes;

    public string? PhotoSize { get; } = photoSize;

    public Task<byte[]?> GetAsync(string key, string size, CancellationToken cancellationToken) => fetch(key, size, cancellationToken);
}
