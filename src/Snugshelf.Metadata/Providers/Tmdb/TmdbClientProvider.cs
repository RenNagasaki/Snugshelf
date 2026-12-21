using Snugshelf.Core.Configuration;

namespace Snugshelf.Metadata.Providers.Tmdb;

/// <summary>Liefert den TMDB-Client, wenn ein Schlüssel konfiguriert ist (<c>Metadata:TmdbApiKey</c>), sonst <c>null</c>.</summary>
public interface ITmdbClientProvider
{
    TmdbClient? Client { get; }
}

/// <summary>TMDB nur mit Schlüssel (<c>Metadata:TmdbApiKey</c> bzw. <c>_FILE</c>, ARCHITECTURE §9).</summary>
public sealed class TmdbClientProvider(SnugshelfSettings settings, TimeProvider time) : ITmdbClientProvider, IDisposable
{
    private readonly Lazy<(HttpClient? Http, TmdbClient? Client)> _client = new(() =>
    {
        if (string.IsNullOrWhiteSpace(settings.Metadata.TmdbApiKey))
            return (null, null);
        var http = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Snugshelf");
        return (http, new TmdbClient(http, settings.Metadata.TmdbApiKey, time));
    });

    public TmdbClient? Client => _client.Value.Client;

    public void Dispose()
    {
        if (_client.IsValueCreated)
            _client.Value.Http?.Dispose();
    }
}
