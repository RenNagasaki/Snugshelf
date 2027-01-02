using System.Runtime.CompilerServices;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Core.Import;
using Snugshelf.Import;
using Snugshelf.Import.Registries;
using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// One call into an addon's import source or one of its optional capabilities (contract 1.6.0, decision 13): a fresh addon
/// scope per call (per enumeration for a list), a time limit on the injected clock per call or per
/// <c>MoveNextAsync</c> that also ends code ignoring its token, the value check of every returned value and
/// <see cref="AddonFailureGuard"/>. An addon's own <see cref="ImportSourceUnavailableException"/> surfaces as
/// <see cref="SourceUnavailableException"/> with the host's code of its reason, else <c>&lt;addonId&gt;.&lt;code&gt;</c>,
/// without a report; a throw, the time limit, a refused value, an undefined reason or an own code off
/// <see cref="ImportRules.FailureCodePattern"/> is reported
/// (<c>addon.handler_failed</c>, once per addon and hour) and surfaces as <see cref="ImportErrors.SourceFailed"/>.
/// Cancellation of the caller's token passes.
/// </summary>
public sealed class AddonImportCalls(AddonFailureGuard guard, TimeProvider time)
{
    public async Task<T> CallAsync<TPoint, T>(LoadedAddon addon, Type pointType, string what, TimeSpan timeout,
        Func<TPoint, CancellationToken, Task<T>> call, Func<T, string?> check, CancellationToken cancellationToken)
        where TPoint : class
    {
        ArgumentNullException.ThrowIfNull(addon);
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(check);
        T result;
        try
        {
            using var limit = new CancellationTokenSource(timeout, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
            result = await Scoped(addon, pointType, call, linked.Token).WaitAsync(timeout, time, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Addon code never stops the core; the failure becomes an outage of the source.
        catch (Exception e)
#pragma warning restore CA1031
        {
            throw Failed(addon.Id, what, e);
        }
        return Checked(addon.Id, what, result, check);
    }

    /// <summary>
    /// A list of the addon: one scope for the whole enumeration, <paramref name="stepTimeout"/> for each
    /// <c>MoveNextAsync</c> and the check of every element. A failure midway throws after the elements already returned.
    /// </summary>
    public async IAsyncEnumerable<T> EnumerateAsync<TPoint, T>(LoadedAddon addon, Type pointType, string what, TimeSpan stepTimeout,
        Func<TPoint, CancellationToken, IAsyncEnumerable<T>> open, Func<T, string?> check,
        [EnumeratorCancellation] CancellationToken cancellationToken)
        where TPoint : class
    {
        ArgumentNullException.ThrowIfNull(addon);
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(check);
        var enumeration = new Enumeration<T>(addon.Services.CreateAsyncScope(), cancellationToken);
        try
        {
            try
            {
                var point = (TPoint)enumeration.Scope.ServiceProvider.GetRequiredService(pointType);
                enumeration.Enumerator = open(point, enumeration.Stop.Token).GetAsyncEnumerator(enumeration.Stop.Token);
            }
#pragma warning disable CA1031 // A source that cannot even start its list is an outage like any other failure.
            catch (Exception e)
#pragma warning restore CA1031
            {
                throw Failed(addon.Id, what, e);
            }
            while (await StepAsync(addon.Id, what, stepTimeout, enumeration, cancellationToken).ConfigureAwait(false))
                yield return Checked(addon.Id, what, enumeration.Enumerator.Current, check);
        }
        finally
        {
            await enumeration.EndAsync().ConfigureAwait(false);
        }
    }

    /// <summary>A synchronous member (a pure function of the addon); a throw or a refused value surfaces as for a call.</summary>
    public T Run<TPoint, T>(LoadedAddon addon, Type pointType, string what, Func<TPoint, T> read, Func<T, string?> check)
        where TPoint : class
    {
        ArgumentNullException.ThrowIfNull(addon);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(check);
        T result;
        try
        {
            using var scope = addon.Services.CreateScope();
            result = read((TPoint)scope.ServiceProvider.GetRequiredService(pointType));
        }
#pragma warning disable CA1031 // Addon code never stops the core; the failure becomes an outage of the source.
        catch (Exception e)
#pragma warning restore CA1031
        {
            throw Failed(addon.Id, what, e);
        }
        return Checked(addon.Id, what, result, check);
    }

    private static async Task<T> Scoped<TPoint, T>(LoadedAddon addon, Type pointType, Func<TPoint, CancellationToken, Task<T>> call,
        CancellationToken cancellationToken)
        where TPoint : class
    {
        await using var scope = addon.Services.CreateAsyncScope();
        var point = (TPoint)scope.ServiceProvider.GetRequiredService(pointType);
        return await call(point, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> StepAsync<T>(string addonId, string what, TimeSpan timeout, Enumeration<T> enumeration,
        CancellationToken cancellationToken)
    {
        var move = enumeration.Enumerator!.MoveNextAsync().AsTask();
        try
        {
            return await move.WaitAsync(timeout, time, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            enumeration.Abandon(move);
            throw;
        }
#pragma warning disable CA1031 // Addon code never stops the core; the failure becomes an outage of the source.
        catch (Exception e)
#pragma warning restore CA1031
        {
            enumeration.Abandon(move);
            throw Failed(addonId, what, e);
        }
    }

    private T Checked<T>(string addonId, string what, T result, Func<T, string?> check)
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
        throw Failed(addonId, what, new AddonInvalidValueException(problem));
    }

    private SourceUnavailableException Failed(string addonId, string what, Exception exception)
    {
        if (exception is ImportSourceUnavailableException own)
        {
            var mapped = ImportSourceMapping.ToCore(addonId, own);
            if (mapped.Code == ImportErrors.SourceFailed)
                guard.Report(addonId, what, new AddonInvalidValueException(own.Reason is { } reason
                    ? $"the failure reason {(int)reason} is not defined."
                    : $"the failure code '{own.Code}' does not match {ImportRules.FailureCodePattern}."));
            return mapped;
        }
        guard.Report(addonId, what, exception);
        return new SourceUnavailableException(ImportErrors.SourceFailed, $"The import source of addon {addonId} failed in {what}.", exception);
    }

    /// <summary>
    /// The state of one guarded enumeration. A step that is abandoned (time limit, failure, cancellation) may still run:
    /// the enumerator and the scope are then disposed once it ends, never while it runs.
    /// </summary>
    private sealed class Enumeration<T>(AsyncServiceScope scope, CancellationToken cancellationToken)
    {
        private Task? _abandoned;

        public AsyncServiceScope Scope { get; } = scope;

        public CancellationTokenSource Stop { get; } = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        public IAsyncEnumerator<T>? Enumerator { get; set; }

        public void Abandon(Task move)
        {
            _abandoned = move;
            Stop.Cancel();
        }

        public async Task EndAsync()
        {
            if (_abandoned is { IsCompleted: false } running)
            {
                _ = running.ContinueWith(_ => DisposeAsync(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default).Unwrap();
                return;
            }
            await DisposeAsync().ConfigureAwait(false);
        }

        private async Task DisposeAsync()
        {
            try
            {
                if (Enumerator is { } enumerator)
                    await enumerator.DisposeAsync().ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Cleanup of addon code after its result is decided; a throw here changes nothing.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
            finally
            {
                await Scope.DisposeAsync().ConfigureAwait(false);
                Stop.Dispose();
            }
        }
    }
}
