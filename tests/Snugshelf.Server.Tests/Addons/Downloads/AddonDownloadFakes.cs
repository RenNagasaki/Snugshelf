using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Snugshelf.Server.Addons.Downloads;

namespace Snugshelf.Server.Tests.Addons.Downloads;

/// <summary>Resolves host names from a map instead of DNS; an unknown host fails like DNS. The rules stay the real ones.</summary>
public sealed class FakeAddressCheck : AddonAddressCheck
{
    public ConcurrentDictionary<string, IPAddress[]> Hosts { get; } = new(StringComparer.OrdinalIgnoreCase);

    public FakeAddressCheck Map(string host, params string[] addresses)
    {
        Hosts[host] = [.. addresses.Select(IPAddress.Parse)];
        return this;
    }

    public override Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(host, out var literal))
            return Task.FromResult<IReadOnlyList<IPAddress>>([literal]);
        return Hosts.TryGetValue(host, out var addresses)
            ? Task.FromResult<IReadOnlyList<IPAddress>>(addresses)
            : throw new SocketException((int)SocketError.HostNotFound);
    }
}

/// <summary>Answers by absolute URL; an unknown URL answers 404. Records every requested URL.</summary>
public sealed class FakeAddonWeb : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, Func<HttpResponseMessage>> _responses = new(StringComparer.Ordinal);

    public ConcurrentQueue<string> Requests { get; } = new();

    public FakeAddonWeb Serve(string url, byte[] body, bool announceLength = true)
    {
        _responses[url] = () =>
        {
            HttpContent content = announceLength ? new ByteArrayContent(body) : new StreamContent(new UnannouncedStream(body));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        };
        return this;
    }

    public FakeAddonWeb Redirect(string url, string location, HttpStatusCode status = HttpStatusCode.Found)
    {
        _responses[url] = () =>
        {
            var response = new HttpResponseMessage(status);
            response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
            return response;
        };
        return this;
    }

    public void Remove(string url) => _responses.TryRemove(url, out _);

    public FakeAddonWeb Status(string url, HttpStatusCode status)
    {
        _responses[url] = () => new HttpResponseMessage(status);
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.AbsoluteUri;
        Requests.Enqueue(url);
        return Task.FromResult(_responses.TryGetValue(url, out var respond) ? respond() : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    /// <summary>A body without a length, so only counting while reading can find it too large.</summary>
    private sealed class UnannouncedStream(byte[] body) : MemoryStream(body)
    {
        public override bool CanSeek => false;
    }
}

/// <summary>Hands out clients on one handler, like the named client with a replaced primary handler.</summary>
public sealed class FakeHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
}
