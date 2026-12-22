using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// One call into an addon's request backend or media manager (contract 1.5.0, decision 6): a fresh addon scope per call
/// (or a returned instance such as an ownership snapshot), a time limit on the injected clock that also ends code
/// ignoring its token, the value check of the result and <see cref="AddonFailureGuard"/>. A throw, the time limit or a
/// refused value is reported (<c>addon.handler_failed</c>, once per addon and hour) and answered with the fallback, the
/// result of a service that did not answer. Cancellation of the caller's token passes.
/// </summary>
public sealed class AddonServiceCalls(AddonFailureGuard guard, TimeProvider time)
{
    public Task<T> CallAsync<TPoint, T>(LoadedAddon addon, Type pointType, string what, TimeSpan timeout,
        Func<TPoint, CancellationToken, Task<T>> call, Func<T, string?> check, Func<T> fallback, CancellationToken cancellationToken)
        where TPoint : class
    {
        ArgumentNullException.ThrowIfNull(addon);
        ArgumentNullException.ThrowIfNull(call);
        return CallAsync(addon.Id, what, timeout, async token =>
        {
            await using var scope = addon.Services.CreateAsyncScope();
            var point = (TPoint)scope.ServiceProvider.GetRequiredService(pointType);
            return await call(point, token).ConfigureAwait(false);
        }, check, fallback, cancellationToken);
    }

    /// <summary>A call on an instance the addon returned earlier (no new scope).</summary>
    public async Task<T> CallAsync<T>(string addonId, string what, TimeSpan timeout, Func<CancellationToken, Task<T>> call,
        Func<T, string?> check, Func<T> fallback, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(fallback);
        T result;
        try
        {
            using var limit = new CancellationTokenSource(timeout, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
            result = await call(linked.Token).WaitAsync(timeout, time, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Addon code never stops the core; the failure becomes a service that did not answer.
        catch (Exception e)
#pragma warning restore CA1031
        {
            guard.Report(addonId, what, e);
            return fallback();
        }
        return Checked(addonId, what, result, check, fallback);
    }

    /// <summary>A synchronous member; a throw or a refused value is reported and answered with <paramref name="fallback"/>.</summary>
    public T Run<TPoint, T>(LoadedAddon addon, Type pointType, string what, Func<TPoint, T> read, Func<T, string?> check, T fallback)
        where TPoint : class
    {
        ArgumentNullException.ThrowIfNull(addon);
        ArgumentNullException.ThrowIfNull(read);
        return Run(addon.Id, what, () =>
        {
            using var scope = addon.Services.CreateScope();
            return read((TPoint)scope.ServiceProvider.GetRequiredService(pointType));
        }, check, fallback);
    }

    /// <summary>A synchronous member of an instance the addon returned earlier.</summary>
    public T Run<T>(string addonId, string what, Func<T> read, Func<T, string?> check, T fallback)
    {
        ArgumentNullException.ThrowIfNull(check);
        var result = guard.Run(addonId, what, () => (true, read()), _ => (false, fallback));
        return result.Item1 ? Checked(addonId, what, result.Item2, check, () => fallback) : fallback;
    }

    private T Checked<T>(string addonId, string what, T result, Func<T, string?> check, Func<T> fallback)
    {
        string? problem;
        try
        {
            problem = check(result);
        }
#pragma warning disable CA1031 // A value the check cannot read (a null list inside a record) is a refused value.
        catch (Exception e)
#pragma warning restore CA1031
        {
            problem = $"the result could not be read ({e.GetType().Name}).";
        }
        if (problem is null)
            return result;
        guard.Report(addonId, what, new AddonInvalidValueException(problem));
        return fallback();
    }
}

/// <summary>A value an addon returned that breaks the contract rules (a key off the pattern, an undeclared action kind, ...).</summary>
public sealed class AddonInvalidValueException(string message) : Exception(message);
