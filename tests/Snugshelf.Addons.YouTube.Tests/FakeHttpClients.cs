using System.Net;
using System.Text;
using Snugshelf.Addons.Abstractions.Http;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>The host's clients over one handler, a new client per call like the host.</summary>
internal sealed class FakeHttpClients(HttpMessageHandler handler) : IAddonHttpClients
{
    public List<(string Name, HttpClient Client)> Created { get; } = [];

    public HttpClient Create(string name)
    {
        var client = new HttpClient(handler, disposeHandler: false);
        Created.Add((name, client));
        return client;
    }
}

/// <summary>Answers every request through a function of request and body and keeps both.</summary>
internal sealed class StubHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> answer) : HttpMessageHandler
{
    public List<(HttpRequestMessage Request, string? Body)> Requests { get; } = [];

    public static HttpResponseMessage Text(HttpStatusCode status, string body, string type = "application/json") =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, type) };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((request, body));
        return answer(request, body);
    }
}
