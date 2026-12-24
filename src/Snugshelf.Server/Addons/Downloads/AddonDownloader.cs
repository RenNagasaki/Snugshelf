using System.Net;
using System.Net.Sockets;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Addons.Install;

namespace Snugshelf.Server.Addons.Downloads;

/// <summary>Fetches addon packages and repository indexes under the download rules of work package scope item 6.</summary>
public interface IAddonDownloader
{
    /// <summary>
    /// Opens the package at <paramref name="url"/>. The caller reads <see cref="AddonDownload.Content"/> to the end
    /// within the 5 minute timeout; reading past <c>Addons:MaxPackageMiB</c> or a failed read throws
    /// <see cref="AddonDownloadException"/>.
    /// </summary>
    Task<AddonDownload> OpenPackageAsync(string url, AddonDownloadTarget target, CancellationToken cancellationToken);

    /// <summary>Reads a repository index the admin entered: at most 1 MiB in 30 seconds.</summary>
    Task<byte[]> FetchIndexAsync(string url, CancellationToken cancellationToken);
}

/// <summary>An open package download; disposing it ends the connection and the timeout.</summary>
public sealed class AddonDownload : IAsyncDisposable
{
    private readonly HttpResponseMessage _response;
    private readonly CancellationTokenSource _timeout;

    internal AddonDownload(Uri url, HttpResponseMessage response, Stream content, CancellationTokenSource timeout)
    {
        Url = url;
        _response = response;
        _timeout = timeout;
        Length = response.Content.Headers.ContentLength;
        Content = content;
    }

    /// <summary>The URL the package came from, after redirects.</summary>
    public Uri Url { get; }

    /// <summary>The announced length, when the server sent one.</summary>
    public long? Length { get; }

    public Stream Content { get; }

    public async ValueTask DisposeAsync()
    {
        await Content.DisposeAsync().ConfigureAwait(false);
        _response.Dispose();
        _timeout.Dispose();
    }
}

/// <summary>
/// Downloads through the named client <see cref="HttpClientName"/>: https only, also after a redirect (followed here, at
/// most <see cref="MaxRedirects"/>), the system proxy, and the address rules of <see cref="IAddonAddressCheck"/> both
/// before each request and in the handler's <see cref="SocketsHttpHandler.ConnectCallback"/> on the address really
/// connected to. Each request closes its connection, so no pooled connection outlives the target it was checked for.
/// </summary>
public sealed class AddonDownloader(IHttpClientFactory clients, IAddonAddressCheck addresses, SnugshelfSettings settings) : IAddonDownloader
{
    public const string HttpClientName = "addon-downloads";
    public const int MaxRedirects = 5;
    public const int MaxIndexBytes = 1024 * 1024;

    public static readonly TimeSpan PackageTimeout = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan IndexTimeout = TimeSpan.FromSeconds(30);

    internal static readonly HttpRequestOptionsKey<AddonDownloadTarget> TargetOption = new("snugshelf.addon-download-target");

    /// <summary>The production handler of <see cref="HttpClientName"/>; tests replace it.</summary>
    public static SocketsHttpHandler CreatePrimaryHandler(IAddonAddressCheck check)
    {
        ArgumentNullException.ThrowIfNull(check);
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = true,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = (context, cancellationToken) => ConnectAsync(check, context, cancellationToken),
        };
    }

    public async Task<AddonDownload> OpenPackageAsync(string url, AddonDownloadTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        var maxBytes = settings.Addons.MaxPackageMiB * 1024L * 1024L;
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(PackageTimeout);
        HttpResponseMessage? response = null;
        try
        {
            (var final, response) = await SendAsync(url, target, timeout.Token, cancellationToken).ConfigureAwait(false);
            if (response.Content.Headers.ContentLength > maxBytes)
                throw TooLarge();
            var body = await ReadStreamAsync(response, timeout.Token, cancellationToken).ConfigureAwait(false);
            var download = new AddonDownload(final, response, new LimitedStream(body, maxBytes, timeout.Token, cancellationToken), timeout);
            response = null;
            return download;
        }
        catch
        {
            response?.Dispose();
            timeout.Dispose();
            throw;
        }
    }

    public async Task<byte[]> FetchIndexAsync(string url, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(IndexTimeout);
        var (_, response) = await SendAsync(url, AddonDownloadTarget.AdminEntered, timeout.Token, cancellationToken).ConfigureAwait(false);
        using (response)
        {
            if (response.Content.Headers.ContentLength > MaxIndexBytes)
                throw IndexTooLarge();
            var body = await ReadStreamAsync(response, timeout.Token, cancellationToken).ConfigureAwait(false);
            await using (body.ConfigureAwait(false))
            {
                using var buffer = new MemoryStream();
                var chunk = new byte[81920];
                while (true)
                {
                    int read;
                    try
                    {
                        read = await body.ReadAsync(chunk, timeout.Token).ConfigureAwait(false);
                    }
                    catch (Exception e) when (ReadFailure(e, cancellationToken) is { } failure)
                    {
                        throw failure;
                    }
                    if (read == 0)
                        return buffer.ToArray();
                    if (buffer.Length + read > MaxIndexBytes)
                        throw IndexTooLarge();
                    buffer.Write(chunk, 0, read);
                }
            }
        }
    }

    /// <summary>Parses an absolute https URL; anything else is <c>addon.url_not_allowed</c>.</summary>
    public static Uri ParseHttps(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new AddonDownloadException(StatusCodes.Status400BadRequest, AddonInstallErrors.UrlNotAllowed, "Only https URLs are allowed.");
        return uri;
    }

    /// <summary>
    /// The addresses of <paramref name="host"/> that <paramref name="target"/> may connect to: never a blocked one, a
    /// private one only when the target allows it for this host. None = <c>addon.url_not_allowed</c>.
    /// </summary>
    public static async Task<IReadOnlyList<IPAddress>> AllowedAddressesAsync(IAddonAddressCheck check, AddonDownloadTarget target, string host,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(target);
        IReadOnlyList<IPAddress> resolved;
        try
        {
            resolved = await check.ResolveAsync(host, cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException e)
        {
            throw new AddonDownloadException(StatusCodes.Status502BadGateway, AddonInstallErrors.DownloadFailed, $"The host '{host}' could not be resolved.",
                inner: e);
        }
        var allowed = resolved.Where(a => !check.IsBlocked(a) && (!check.IsPrivate(a) || target.AllowsPrivate(host))).ToList();
        if (allowed.Count == 0)
        {
            throw new AddonDownloadException(StatusCodes.Status400BadRequest, AddonInstallErrors.UrlNotAllowed,
                $"The address of '{host}' is not allowed for this download.", ProblemText.Of("problems.addon.url_not_allowed.address"));
        }
        return allowed;
    }

    private async Task<(Uri Url, HttpResponseMessage Response)> SendAsync(string url, AddonDownloadTarget target, CancellationToken token,
        CancellationToken callerToken)
    {
        var current = ParseHttps(url);
        var client = clients.CreateClient(HttpClientName);
        for (var redirects = 0; ; redirects++)
        {
            await AllowedAddressesAsync(addresses, target, AddonDownloadTarget.HostOf(current), token).ConfigureAwait(false);
            HttpResponseMessage response;
            using (var request = new HttpRequestMessage(HttpMethod.Get, current))
            {
                request.Options.Set(TargetOption, target);
                request.Headers.ConnectionClose = true;
                try
                {
                    response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                }
                catch (Exception e) when (ReadFailure(e, callerToken) is { } failure)
                {
                    throw failure;
                }
            }
            if (IsRedirect(response.StatusCode))
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (redirects == MaxRedirects)
                    throw Failed($"More than {MaxRedirects} redirects.");
                if (location is null)
                    throw Failed("A redirect without a target.");
                current = new Uri(current, location);
                if (current.Scheme != Uri.UriSchemeHttps)
                    throw new AddonDownloadException(StatusCodes.Status400BadRequest, AddonInstallErrors.UrlNotAllowed, "A redirect left https.");
                continue;
            }
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                response.Dispose();
                throw Failed($"The server answered HTTP {status}.");
            }
            return (current, response);
        }
    }

    private static async Task<Stream> ReadStreamAsync(HttpResponseMessage response, CancellationToken token, CancellationToken callerToken)
    {
        try
        {
            return await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        }
        catch (Exception e) when (ReadFailure(e, callerToken) is { } failure)
        {
            throw failure;
        }
    }

    private static bool IsRedirect(HttpStatusCode status) => status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found
        or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    /// <summary>The download failure of <paramref name="e"/>, or null when it is the caller's cancellation or unknown.</summary>
    internal static AddonDownloadException? ReadFailure(Exception e, CancellationToken callerToken) => e switch
    {
        AddonDownloadException => null,
        OperationCanceledException when callerToken.IsCancellationRequested => null,
        OperationCanceledException => Failed("The download timed out.", e),
        HttpRequestException { InnerException: AddonDownloadException refused } => refused,
        HttpRequestException or IOException => Failed(e.Message, e),
        _ => null,
    };

    private static AddonDownloadException Failed(string message, Exception? inner = null) =>
        new(StatusCodes.Status502BadGateway, AddonInstallErrors.DownloadFailed, message, inner: inner);

    internal static AddonDownloadException TooLarge() =>
        new(StatusCodes.Status413PayloadTooLarge, AddonInstallErrors.PackageTooLarge, "The package is larger than Addons:MaxPackageMiB.");

    private static AddonDownloadException IndexTooLarge() =>
        new(StatusCodes.Status400BadRequest, AddonInstallErrors.RepositoryInvalid, $"The index is larger than {MaxIndexBytes} bytes.");

    private static async ValueTask<Stream> ConnectAsync(IAddonAddressCheck check, SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var endpoint = context.DnsEndPoint;
        var request = context.InitialRequestMessage;
        IReadOnlyList<IPAddress> allowed;
        if (request.RequestUri is { } uri && string.Equals(AddonDownloadTarget.HostOf(uri), endpoint.Host, StringComparison.OrdinalIgnoreCase))
        {
            var target = request.Options.TryGetValue(TargetOption, out var value) ? value : AddonDownloadTarget.PublicOnly;
            allowed = await AllowedAddressesAsync(check, target, endpoint.Host, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // A connection to the operator's proxy: the proxy resolves the target, whose host was checked before the request.
            allowed = await check.ResolveAsync(endpoint.Host, cancellationToken).ConfigureAwait(false);
        }
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync([.. allowed], endpoint.Port, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>The response body with the package size limit and the download failures mapped to <see cref="AddonDownloadException"/>.</summary>
    private sealed class LimitedStream(Stream inner, long maxBytes, CancellationToken timeout, CancellationToken callerToken) : Stream
    {
        private long _read;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _read;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout, cancellationToken);
            int read;
            try
            {
                read = await inner.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested && ReadFailure(e, callerToken) is { } failure)
            {
                throw failure;
            }
            _read += read;
            if (_read > maxBytes)
                throw TooLarge();
            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }
}
