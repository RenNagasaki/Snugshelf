using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Metadata.Discover;

/// <summary>
/// Catalogue title details shared by the Discover detail page and the extras of library items (D149, D155 (3), (11)): kept
/// for <see cref="DiscoverService.CacheFor"/>, at most 300 titles, keyed by provider, content kind, key, text language,
/// rating country and the sorted set of video languages, so viewers with the same languages share an entry and a running
/// provider call (<see cref="SharedProviderCalls"/>). The ranking per viewer happens after the cache.
/// </summary>
public interface ITitleDetailsCache
{
    /// <summary><c>null</c> when the provider does not know the title; its <c>ProviderUnavailableException</c> passes through.</summary>
    Task<CatalogueTitleDetails?> GetAsync(string providerId, ICatalogueProvider provider, CatalogueDetailsQuery query, CancellationToken cancellationToken);
}

public sealed class TitleDetailsCache(TimeProvider time, SharedProviderCalls calls) : ITitleDetailsCache
{
    private const int MaxCached = 300;

    private sealed record Key(string Provider, string ContentKind, string TitleKey, string Language, string RatingCountry, string VideoLanguages);

    private readonly ConcurrentDictionary<Key, (CatalogueTitleDetails Details, DateTimeOffset ExpiresAt)> _details = new();

    public Task<CatalogueTitleDetails?> GetAsync(string providerId, ICatalogueProvider provider, CatalogueDetailsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(providerId);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(query);
        IReadOnlyList<string> set = [.. query.VideoLanguages.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        var key = new Key(providerId, query.ContentKind, query.Key, query.Language, query.RatingCountry, string.Join(',', set));
        return Cached(key) is { } cached
            ? Task.FromResult<CatalogueTitleDetails?>(cached)
            : calls.RunAsync(key, token => LoadAsync(key, provider, query with { VideoLanguages = set }, token), cancellationToken);
    }

    private CatalogueTitleDetails? Cached(Key key) =>
        _details.TryGetValue(key, out var cached) && cached.ExpiresAt > time.GetUtcNow() ? cached.Details : null;

    private async Task<CatalogueTitleDetails?> LoadAsync(Key key, ICatalogueProvider provider, CatalogueDetailsQuery query, CancellationToken cancellationToken)
    {
        // A call that ended between the caller's look and this start has already cached its answer.
        if (Cached(key) is { } cached)
            return cached;
        var details = await provider.GetTitleDetailsAsync(query, cancellationToken).ConfigureAwait(false);
        if (details is not null)
        {
            if (_details.Count >= MaxCached)
                _details.Clear();
            _details[key] = (details, time.GetUtcNow() + DiscoverService.CacheFor);
        }
        return details;
    }
}

/// <summary>
/// One running catalogue provider call per cache key, shared by every request that waits for it. It belongs to no request:
/// a caller that stops waiting ends only its own wait. A call nobody waits for any more is abandoned: at most
/// <see cref="MaxAbandoned"/> of them run on, so their answers are cached, further ones are cancelled. All end when the
/// host stops. Only the provider's answer is shared; what depends on the viewer happens after it.
/// </summary>
public sealed class SharedProviderCalls(IHostApplicationLifetime lifetime)
{
    public const int MaxAbandoned = 8;

    private readonly Lock _gate = new();
    private readonly Dictionary<object, Call> _running = [];
    private int _abandoned;

    private sealed class Call(CancellationTokenSource source)
    {
        public CancellationTokenSource Source { get; } = source;

        public Task Task { get; set; } = Task.CompletedTask;

        public int Waiters { get; set; }

        public bool Ended { get; set; }
    }

    /// <summary>
    /// The answer of the running call for <paramref name="key"/>, else of a new one through <paramref name="load"/>, which
    /// caches the answer itself. <paramref name="key"/> compares by value and has a type of its own per cache.
    /// </summary>
    /// <exception cref="ProviderUnavailableException">The provider failed, or the host stops.</exception>
    public async Task<T> RunAsync<T>(object key, Func<CancellationToken, Task<T>> load, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(load);
        cancellationToken.ThrowIfCancellationRequested();
        var call = Join(key, load);
        try
        {
            return await ((Task<T>)call.Task).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (lifetime.ApplicationStopping.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new ProviderUnavailableException("The server is stopping.", e);
        }
        finally
        {
            Leave(key, call);
        }
    }

    private Call Join<T>(object key, Func<CancellationToken, Task<T>> load)
    {
        lock (_gate)
        {
            if (_running.TryGetValue(key, out var running))
            {
                if (running.Waiters++ == 0)
                    _abandoned--;
                return running;
            }

            var call = new Call(CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping)) { Waiters = 1 };
            _running[key] = call;
            // The call outlives its first request, so it must not carry that request's context.
            using (ExecutionContext.IsFlowSuppressed() ? default(AsyncFlowControl?) : ExecutionContext.SuppressFlow())
                call.Task = Task.Run(() => LoadAsync(key, call, load), CancellationToken.None);
            _ = call.Task.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return call;
        }
    }

    private async Task<T> LoadAsync<T>(object key, Call call, Func<CancellationToken, Task<T>> load)
    {
        try
        {
            return await load(call.Source.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (!call.Ended)
                {
                    End(key, call);
                    if (call.Waiters == 0)
                        _abandoned--;
                    call.Source.Dispose();
                }
            }
        }
    }

    private void Leave(object key, Call call)
    {
        lock (_gate)
        {
            if (--call.Waiters > 0 || call.Ended)
                return;
            if (_abandoned < MaxAbandoned)
            {
                _abandoned++;
                return;
            }
            End(key, call);
        }
        call.Source.Cancel();
        call.Source.Dispose();
    }

    private void End(object key, Call call)
    {
        call.Ended = true;
        _running.Remove(key);
    }
}
