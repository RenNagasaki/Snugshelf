using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Notices;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Notices;

/// <summary>Admin-Hinweise auf beiden Providern (DATA_MODEL): Dedupe über (Code, Scope), Wiederöffnen, Liste, Bestätigen.</summary>
public sealed class AdminNoticeTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private sealed class Running(TestDatabase db, TestHost host) : IAsyncDisposable
    {
        public TestHost Host => host;

        public IAdminNotices Notices => host.Services.GetRequiredService<IAdminNotices>();

        public async ValueTask DisposeAsync()
        {
            await host.DisposeAsync();
            db.Dispose();
        }
    }

    private async Task<Running> StartAsync(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var host = await db.StartHostWithTestAuthAsync(Ct);
        Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
        return new Running(db, host);
    }

    private static async Task<List<AdminNotice>> RowsAsync(TestHost host)
    {
        await using var db = await host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);
        return await db.AdminNotices.AsNoTracking().ToListAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Same_code_and_scope_is_counted_not_duplicated(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);

        var first = await running.Notices.RaiseAsync(AdminNoticeSeverity.Warning, "test.repeat", "lib-1", "first", Ct);
        var second = await running.Notices.RaiseAsync(AdminNoticeSeverity.Error, "test.repeat", "lib-1", "second", Ct);
        await running.Notices.RaiseAsync(AdminNoticeSeverity.Warning, "test.repeat", "lib-2", "other scope", Ct);
        await running.Notices.RaiseAsync(AdminNoticeSeverity.Warning, "test.other", "lib-1", "other code", Ct);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(2, second.Count);
        Assert.Equal("second", second.Message);
        Assert.Equal(AdminNoticeSeverity.Error, second.Severity);
        Assert.True(second.LastSeenAt >= first.LastSeenAt);
        Assert.Equal(first.CreatedAt, second.CreatedAt);
        Assert.Equal(3, (await RowsAsync(running.Host)).Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Parallel_raises_create_one_row(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);

        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            running.Notices.RaiseAsync(AdminNoticeSeverity.Info, "test.parallel", string.Empty, "m", Ct)));

        var row = Assert.Single(await RowsAsync(running.Host));
        Assert.Equal(10, row.Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Acknowledged_notice_reopens_on_repeat(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        var adminId = Guid.CreateVersion7();
        using var client = running.Host.CreateClient();
        client.DefaultRequestHeaders.Authorization = TestAuth.Admin(adminId);
        var notice = await running.Notices.RaiseAsync(AdminNoticeSeverity.Warning, "test.reopen", string.Empty, "m", Ct);

        using var ack = await client.PostAsync($"/api/v1/admin/notices/{notice.Id}/ack", null, Ct);
        var acknowledged = await ack.Content.ReadFromJsonAsync<AdminNoticeView>(Json, Ct);

        Assert.Equal(HttpStatusCode.OK, ack.StatusCode);
        Assert.Equal(adminId, acknowledged!.AcknowledgedBy);
        Assert.NotNull(acknowledged.AcknowledgedAt);
        Assert.Empty((await client.GetFromJsonAsync<List<AdminNoticeView>>("/api/v1/admin/notices", Json, Ct))!);
        Assert.Single((await client.GetFromJsonAsync<List<AdminNoticeView>>("/api/v1/admin/notices?includeAcknowledged=true", Json, Ct))!);

        var reopened = await running.Notices.RaiseAsync(AdminNoticeSeverity.Warning, "test.reopen", string.Empty, "again", Ct);

        Assert.Null(reopened.AcknowledgedAt);
        Assert.Null(reopened.AcknowledgedBy);
        Assert.Equal(2, reopened.Count);
        var open = Assert.Single((await client.GetFromJsonAsync<List<AdminNoticeView>>("/api/v1/admin/notices", Json, Ct))!);
        Assert.Equal(notice.Id, open.Id);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task List_puts_open_notices_first_newest_on_top(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        using var client = running.Host.CreateClient();
        client.DefaultRequestHeaders.Authorization = TestAuth.Admin(Guid.CreateVersion7());
        var done = await running.Notices.RaiseAsync(AdminNoticeSeverity.Info, "test.done", string.Empty, "m", Ct);
        await running.Notices.RaiseAsync(AdminNoticeSeverity.Info, "test.older", string.Empty, "m", Ct);
        await Task.Delay(20, Ct);
        await running.Notices.RaiseAsync(AdminNoticeSeverity.Info, "test.newer", string.Empty, "m", Ct);
        (await client.PostAsync($"/api/v1/admin/notices/{done.Id}/ack", null, Ct)).Dispose();

        var list = await client.GetFromJsonAsync<List<AdminNoticeView>>("/api/v1/admin/notices?includeAcknowledged=true", Json, Ct);

        Assert.Equal(["test.newer", "test.older", "test.done"], list!.Select(n => n.Code));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Raise_and_ack_publish_notice_events(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        var seen = new List<AdminNoticeView>();
        using var _ = running.Host.Services.GetRequiredService<IEventBus>().Subscribe<AdminNoticeChanged>(e => seen.Add(e.Notice));
        using var client = running.Host.CreateClient();
        client.DefaultRequestHeaders.Authorization = TestAuth.Admin(Guid.CreateVersion7());

        var notice = await running.Notices.RaiseAsync(AdminNoticeSeverity.Info, "test.events", string.Empty, "m", Ct);
        (await client.PostAsync($"/api/v1/admin/notices/{notice.Id}/ack", null, Ct)).Dispose();

        Assert.Equal(2, seen.Count);
        Assert.Null(seen[0].AcknowledgedAt);
        Assert.NotNull(seen[1].AcknowledgedAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Notices_api_is_for_admins_only(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        using var client = running.Host.CreateClient();
        var notice = await running.Notices.RaiseAsync(AdminNoticeSeverity.Info, "test.forbidden", string.Empty, "m", Ct);

        using var anonymous = await client.GetAsync("/api/v1/admin/notices", Ct);
        client.DefaultRequestHeaders.Authorization = TestAuth.User(Guid.CreateVersion7());
        using var user = await client.GetAsync("/api/v1/admin/notices", Ct);
        using var userAck = await client.PostAsync($"/api/v1/admin/notices/{notice.Id}/ack", null, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, user.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, userAck.StatusCode);
        Assert.Null(Assert.Single(await RowsAsync(running.Host)).AcknowledgedAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Ack_of_unknown_notice_is_404_with_code(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        using var client = running.Host.CreateClient();
        client.DefaultRequestHeaders.Authorization = TestAuth.Admin(Guid.CreateVersion7());

        using var response = await client.PostAsync($"/api/v1/admin/notices/{Guid.CreateVersion7()}/ack", null, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("notice.not_found", doc.RootElement.GetProperty("code").GetString());
    }
}
