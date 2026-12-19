using System.Net;
using Snugshelf.Core.Configuration;

namespace Snugshelf.Metadata.Tests.Anime;

/// <summary>Every named client goes to one handler.</summary>
internal sealed class HandlerFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}

/// <summary>A clock the test moves by hand.</summary>
internal sealed class ManualClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Answers from a queue (the last one repeats) and records every request body.</summary>
internal sealed class RecordedAnswers : HttpMessageHandler
{
    private readonly Queue<Func<HttpResponseMessage>> _answers = new();

    public List<string> Bodies { get; } = [];

    public List<Uri> Urls { get; } = [];

    public RecordedAnswers Then(HttpStatusCode status, string body, params (string Name, string Value)[] headers)
    {
        _answers.Enqueue(() =>
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(body) };
            foreach (var (name, value) in headers)
            {
                if (name == "Retry-After")
                    response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(int.Parse(value, System.Globalization.CultureInfo.InvariantCulture)));
                else
                    response.Headers.Add(name, value);
            }
            return response;
        });
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Urls.Add(request.RequestUri!);
        Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
        var answer = _answers.Count > 1 ? _answers.Dequeue() : _answers.Peek();
        return answer();
    }
}

/// <summary>Settings whose cache path is a fresh temp folder, removed on dispose.</summary>
internal sealed class TempCache : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "snugshelf-anime-" + Guid.NewGuid().ToString("N"));

    public SnugshelfSettings Settings { get; }

    public TempCache()
    {
        Directory.CreateDirectory(Root);
        Settings = new SnugshelfSettings { Paths = new PathsSettings { Cache = Root } };
    }

    public void Dispose()
    {
        if (Directory.Exists(Root))
            Directory.Delete(Root, recursive: true);
    }
}
