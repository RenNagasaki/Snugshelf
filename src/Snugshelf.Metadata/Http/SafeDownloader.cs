using System.Net;
using System.Net.Sockets;

namespace Snugshelf.Metadata.Http;

/// <summary>
/// SSRF-Schutz (ARCHITECTURE §5) für alle Downloads aus fremden Daten (NFO-<c>&lt;thumb&gt;</c>, Provider-URLs):
/// gesperrt sind Loopback, Link-Local, die Metadaten-Adressen der Clouds, „unspezifiziert“ und Multicast. Private
/// Netze bleiben erlaubt (lokale Bildserver). Ausgenommen sind nur URLs, die ein Admin selbst konfiguriert (*arr, Plex),
/// die laufen nicht hierüber.
/// </summary>
public static class AddressPolicy
{
    private static readonly IPAddress[] MetadataAddresses =
    [
        IPAddress.Parse("169.254.169.254"), // AWS, GCP, Azure, OpenStack
        IPAddress.Parse("169.254.170.2"),   // AWS ECS
        IPAddress.Parse("100.100.100.200"), // Alibaba Cloud
        IPAddress.Parse("fd00:ec2::254"),   // AWS IPv6
    ];

    public static bool IsBlocked(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || MetadataAddresses.Contains(address))
            return true;
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 0                         // 0.0.0.0/8
                || (b[0] == 169 && b[1] == 254)      // Link-Local
                || b[0] >= 224;                      // Multicast und reserviert
        }
        return address.Equals(IPAddress.IPv6None) || address.Equals(IPAddress.IPv6Any)
            || address.IsIPv6LinkLocal || address.IsIPv6Multicast || address.IsIPv6SiteLocal;
    }
}

/// <summary>Ein Download wurde abgelehnt oder abgebrochen (Adresse, Schema, Größe, Zeit, HTTP-Status).</summary>
public sealed class DownloadRejectedException(string reason, Exception? inner = null) : Exception(reason, inner)
{
    public string Reason { get; } = reason;
}

public sealed record DownloadLimits(long MaxBytes, TimeSpan Timeout)
{
    /// <summary>20 MB, 30 s: genug für Poster und Hintergründe in Originalgröße.</summary>
    public static DownloadLimits Default { get; } = new(20 * 1024 * 1024, TimeSpan.FromSeconds(30));
}

/// <summary>
/// Lädt Bilder aus fremden URLs. Die Adressprüfung sitzt im <see cref="SocketsHttpHandler.ConnectCallback"/>: geprüft
/// wird die Adresse, mit der wirklich verbunden wird, auch nach Weiterleitungen und gegen DNS-Rebinding.
/// </summary>
public sealed class SafeDownloader : IDisposable
{
    private readonly HttpClient _client;
    private readonly DownloadLimits _limits;

    /// <summary>Für Tests mit eigenem Handler. Die Adressprüfung des Produktions-Handlers liefert <see cref="CreateHandler"/>.</summary>
    public SafeDownloader(HttpMessageHandler handler, DownloadLimits limits)
    {
        _client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("Snugshelf");
        _limits = limits;
    }

    public SafeDownloader()
        : this(CreateHandler(), DownloadLimits.Default)
    {
    }

    public static SocketsHttpHandler CreateHandler() => CreateHandler(followRedirects: true, ResolveAsync, AddressPolicy.IsBlocked);

    /// <summary>
    /// The handler with another resolver and address rule, or without automatic redirects. A refused address surfaces as
    /// <see cref="HttpRequestException"/> around a <see cref="DownloadRejectedException"/>.
    /// </summary>
    public static SocketsHttpHandler CreateHandler(bool followRedirects,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolve, Func<IPAddress, bool> isBlocked)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        ArgumentNullException.ThrowIfNull(isBlocked);
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = followRedirects,
            MaxAutomaticRedirections = 3,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            UseCookies = false,
            UseProxy = false,
            ConnectCallback = (context, cancellationToken) => ConnectAsync(context, resolve, isBlocked, cancellationToken),
        };
    }

    private static async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken) =>
        IPAddress.TryParse(host, out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);

    /// <summary>Löst den Namen auf und verbindet nur mit einer erlaubten Adresse.</summary>
    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolve, Func<IPAddress, bool> isBlocked, CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        var addresses = await resolve(host, cancellationToken).ConfigureAwait(false);
        var allowed = addresses.Where(a => !isBlocked(a)).ToList();
        if (allowed.Count == 0)
            throw new DownloadRejectedException($"Address of '{host}' is not allowed.");
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync([.. allowed], context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Lädt höchstens <see cref="DownloadLimits.MaxBytes"/> in <see cref="DownloadLimits.Timeout"/>.</summary>
    public Task<byte[]> DownloadAsync(Uri uri, CancellationToken cancellationToken) => DownloadAsync(uri, _limits.MaxBytes, null, cancellationToken);

    /// <summary>
    /// Wie <see cref="DownloadAsync(Uri, CancellationToken)"/>, höchstens <paramref name="maxBytes"/> (nie mehr als die
    /// Grenze des Downloaders) und, wenn gesetzt, nur mit dem Content-Type <paramref name="mediaType"/> (Titelmusik, D125).
    /// </summary>
    public async Task<byte[]> DownloadAsync(Uri uri, long maxBytes, string? mediaType, CancellationToken cancellationToken)
    {
        maxBytes = Math.Min(maxBytes, _limits.MaxBytes);
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new DownloadRejectedException("Only http and https are allowed.");
        if (IPAddress.TryParse(uri.IdnHost.Trim('[', ']'), out var literal) && AddressPolicy.IsBlocked(literal))
            throw new DownloadRejectedException($"Address '{literal}' is not allowed.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_limits.Timeout);
        try
        {
            using var response = await _client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new DownloadRejectedException($"HTTP {(int)response.StatusCode}.");
            if (response.Content.Headers.ContentLength > maxBytes)
                throw new DownloadRejectedException("Too large.");
            if (mediaType is not null && !string.Equals(response.Content.Headers.ContentType?.MediaType, mediaType, StringComparison.OrdinalIgnoreCase))
                throw new DownloadRejectedException($"Content type is not {mediaType}.");
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                    throw new DownloadRejectedException("Too large.");
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }
        catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DownloadRejectedException("Timed out.", e);
        }
        catch (HttpRequestException e) when (e.InnerException is DownloadRejectedException rejected)
        {
            throw new DownloadRejectedException(rejected.Reason, e);
        }
        catch (HttpRequestException e)
        {
            throw new DownloadRejectedException(e.Message, e);
        }
    }

    public void Dispose() => _client.Dispose();
}
