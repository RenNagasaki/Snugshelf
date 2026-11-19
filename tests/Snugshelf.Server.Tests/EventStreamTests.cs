using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Notices;
using Snugshelf.Server.Events;

namespace Snugshelf.Server.Tests;

/// <summary><c>GET /api/v1/events</c> ohne echte Anmeldung (Platzhalter bis T10): immer 401.</summary>
public sealed class EventStreamAuthTests(SnugshelfFactory factory) : IClassFixture<SnugshelfFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Events_without_header_is_401_problem_json()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/events", HttpCompletionOption.ResponseHeadersRead, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains(response.Headers.WwwAuthenticate, h => h.Scheme == "Bearer");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("auth.unauthorized", doc.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Events_with_a_query_token_is_still_401()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/events?access_token=abc&st=abc", HttpCompletionOption.ResponseHeadersRead, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Admin_notices_without_header_is_401()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/admin/notices", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}

/// <summary>Event-Stream mit Test-Anmeldung: Header, Heartbeat, Empfänger je Event-Typ, Wiederaufnahme.</summary>
public sealed class EventStreamTests(TestAuthFactory factory) : IClassFixture<TestAuthFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private EventHub Hub => factory.Services.GetRequiredService<EventHub>();

    private IEventBus Bus => factory.Services.GetRequiredService<IEventBus>();

    private sealed class OpenStream(HttpClient client, HttpResponseMessage response, SseReader reader) : IAsyncDisposable
    {
        public HttpResponseMessage Response => response;

        public SseReader Reader => reader;

        public ValueTask DisposeAsync()
        {
            reader.Dispose();
            response.Dispose();
            client.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private async Task<OpenStream> OpenAsync(AuthenticationHeaderValue auth, string? lastEventId = null)
    {
        var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/events");
        request.Headers.Authorization = auth;
        if (lastEventId is not null)
            request.Headers.Add("Last-Event-ID", lastEventId);
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var reader = new SseReader(await response.Content.ReadAsStreamAsync(Ct));
        var connected = await reader.ReadAsync(Ct);
        Assert.Equal("connected", connected.Comment);
        return new OpenStream(client, response, reader);
    }

    private static AdminNoticeChanged Notice(string code) => new(new AdminNoticeView(
        Guid.CreateVersion7(), AdminNoticeSeverity.Warning, code, string.Empty, "test", 1,
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null));

    [Fact]
    public async Task Stream_has_sse_headers_against_proxy_buffering()
    {
        await using var stream = await OpenAsync(TestAuth.User(Guid.CreateVersion7()));

        Assert.Equal("text/event-stream", stream.Response.Content.Headers.ContentType?.MediaType);
        Assert.True(stream.Response.Headers.CacheControl?.NoCache);
        Assert.Equal("no", Assert.Single(stream.Response.Headers.GetValues("X-Accel-Buffering")));
    }

    [Fact]
    public async Task Stream_sends_heartbeat_comments()
    {
        await using var stream = await OpenAsync(TestAuth.User(Guid.CreateVersion7()));

        var item = await stream.Reader.ReadAsync(Ct);

        Assert.True(item.IsHeartbeat);
    }

    [Fact]
    public void Production_heartbeat_is_15_seconds() =>
        Assert.Equal(TimeSpan.FromSeconds(15), new EventStreamOptions().HeartbeatInterval);

    [Fact]
    public async Task Notice_reaches_admins_only()
    {
        await using var admin = await OpenAsync(TestAuth.Admin(Guid.CreateVersion7()));
        await using var user = await OpenAsync(TestAuth.User(Guid.CreateVersion7()));
        var code = $"test.notice_{Guid.NewGuid():N}";

        Bus.Publish(Notice(code));

        var received = await admin.Reader.ReadEventAsync(Ct);
        Assert.Equal("notice", received.Event);
        using var data = JsonDocument.Parse(received.Data!);
        Assert.Equal(code, data.RootElement.GetProperty("code").GetString());
        Assert.Equal("warning", data.RootElement.GetProperty("severity").GetString());
        Assert.StartsWith($"{Hub.VersionTag}-{Hub.BootId}-", received.Id, StringComparison.Ordinal);
        // Zwei Heartbeats ohne Event dazwischen: Das Event wäre vor dem zweiten gekommen.
        Assert.Empty(await user.Reader.ReadEventsUntilHeartbeatsAsync(2, Ct));
    }

    [Fact]
    public async Task Unknown_last_event_id_yields_resync_for_users_and_admins()
    {
        foreach (var auth in new[] { TestAuth.User(Guid.CreateVersion7()), TestAuth.Admin(Guid.CreateVersion7()) })
        {
            await using var stream = await OpenAsync(auth, $"{Hub.VersionTag}-000000000000-5");

            var received = await stream.Reader.ReadEventAsync(Ct);

            Assert.Equal("resync", received.Event);
            Assert.StartsWith($"{Hub.VersionTag}-{Hub.BootId}-", received.Id, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Garbage_last_event_id_yields_resync()
    {
        await using var stream = await OpenAsync(TestAuth.User(Guid.CreateVersion7()), "not-an-id");

        Assert.Equal("resync", (await stream.Reader.ReadEventAsync(Ct)).Event);
    }

    [Fact]
    public async Task Id_of_another_version_yields_server_updated_then_resync_for_users_and_admins()
    {
        foreach (var auth in new[] { TestAuth.User(Guid.CreateVersion7()), TestAuth.Admin(Guid.CreateVersion7()) })
        {
            await using var stream = await OpenAsync(auth, "00000000-000000000000-1");

            var updated = await stream.Reader.ReadEventAsync(Ct);
            var resync = await stream.Reader.ReadEventAsync(Ct);

            Assert.Equal("server-updated", updated.Event);
            using var data = JsonDocument.Parse(updated.Data!);
            Assert.False(string.IsNullOrEmpty(data.RootElement.GetProperty("version").GetString()));
            Assert.Equal("resync", resync.Event);
        }
    }

    [Fact]
    public async Task Reconnect_with_last_event_id_replays_missed_events()
    {
        var adminId = Guid.CreateVersion7();
        string lastId;
        await using (var first = await OpenAsync(TestAuth.Admin(adminId)))
        {
            Bus.Publish(Notice("test.first"));
            lastId = (await first.Reader.ReadEventAsync(Ct)).Id!;
        }
        Bus.Publish(Notice("test.missed"));

        await using var second = await OpenAsync(TestAuth.Admin(adminId), lastId);
        var replayed = await second.Reader.ReadEventAsync(Ct);

        Assert.Equal("notice", replayed.Event);
        Assert.Contains("test.missed", replayed.Data, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Closing_a_user_ends_the_stream()
    {
        var userId = Guid.CreateVersion7();
        await using var stream = await OpenAsync(TestAuth.User(userId));

        Assert.Equal(1, Hub.CloseUser(userId));

        await Assert.ThrowsAsync<EndOfStreamException>(async () =>
        {
            while (true)
                await stream.Reader.ReadAsync(Ct);
        });
    }
}
