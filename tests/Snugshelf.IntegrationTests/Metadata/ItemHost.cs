using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Api;
using Snugshelf.Server.Libraries;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>
/// Gemeinsamer Aufbau der Tests für Metadaten und harte Löschung: Host mit Test-Anmeldung auf einer frischen DB,
/// Bibliotheken über die API, Items direkt in der DB (der Scanner kommt aus einem anderen Plan).
/// </summary>
internal sealed class ItemHost(TestDatabase db, TestHost host) : IAsyncDisposable
{
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public TestDatabase Db => db;

    public TestHost Host => host;

    public Guid AdminId { get; private init; } = Guid.CreateVersion7();

    public HttpClient Client { get; } = host.CreateClient();

    public static async Task<ItemHost> StartAsync(DatabaseKind kind, PostgresFixture postgres, Action<IServiceCollection>? services = null)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var host = await StartHostAsync(db, services);
        var running = new ItemHost(db, host);
        // Der handelnde Admin steht im Sicherheits-Audit (FK auf User), also als echte Zeile.
        await using var context = await running.ContextAsync();
        context.Users.Add(new User { Id = running.AdminId, Name = "admin", NameKey = "admin", Role = UserRole.Admin, CreatedAt = DateTimeOffset.UtcNow });
        await context.SaveChangesAsync(Ct);
        return running;
    }

    public static async Task<TestHost> StartHostAsync(TestDatabase db, Action<IServiceCollection>? services = null)
    {
        var host = await db.StartHostAsync(s =>
        {
            s.AddTestAuth();
            services?.Invoke(s);
        }, Ct);
        Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
        return host;
    }

    /// <summary>
    /// Host beenden und auf derselben DB neu starten (Startschritte laufen erneut, wartende Jobs bleiben liegen). Danach gilt
    /// nur noch der zurückgegebene Host, dieser wird nicht mehr entsorgt.
    /// </summary>
    public async Task<ItemHost> RestartAsync(Action<IServiceCollection>? services = null)
    {
        Client.Dispose();
        await host.DisposeAsync();
        return new ItemHost(db, await StartHostAsync(db, services)) { AdminId = AdminId };
    }

    public string Folder(string name)
    {
        var path = Path.Combine(db.Root, "media", name);
        Directory.CreateDirectory(path);
        return path;
    }

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null, Guid? userId = null)
    {
        var request = new HttpRequestMessage(method, "/api/v1" + url) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = userId is { } id ? TestAuth.User(id) : TestAuth.Admin(AdminId);
        return Client.SendAsync(request, Ct);
    }

    public async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        Assert.True(response.StatusCode == expected, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (await response.Content.ReadFromJsonAsync<T>(Json, Ct))!;
    }

    public static async Task<string> CodeAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("code").GetString()!;

    public async Task<LibraryView> CreateLibraryAsync(string name, string type, string folder, object? settings = null)
    {
        var response = await SendAsync(HttpMethod.Post, "/libraries", new { name, type, folders = new[] { folder }, settings });
        return await ReadAsync<LibraryView>(response, HttpStatusCode.Created);
    }

    public async Task<SnugshelfDbContext> ContextAsync() =>
        await host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);

    /// <summary>
    /// Ein Item mit Version und Datei (falls <paramref name="file"/>), wie der Scanner es anlegen würde, also mit
    /// <see cref="AddedAtSource.Scan"/> (der Enum-Standard wäre <see cref="AddedAtSource.Import"/>).
    /// </summary>
    public async Task<Item> AddItemAsync(Guid libraryId, ItemKind kind, string title, Guid? parentId = null, string? file = null, int? index = null,
        Guid? folderId = null, DateTimeOffset? removedAt = null, AddedAtSource addedAtSource = AddedAtSource.Scan)
    {
        var now = DateTimeOffset.UtcNow;
        var item = new Item
        {
            LibraryId = libraryId, ParentId = parentId, Kind = kind, Title = title, SortTitle = title, IndexNumber = index,
            AddedAt = now, AddedAtSource = addedAtSource, CreatedAt = now, UpdatedAt = now, RemovedAt = removedAt,
        };
        await using var context = await ContextAsync();
        context.Items.Add(item);
        if (file is not null)
        {
            var version = new MediaVersion { ItemId = item.Id };
            var mediaFile = new MediaFile { MediaVersionId = version.Id, Path = file, MTime = now, Size = 1, LibraryFolderId = folderId };
            context.AddRange(version, mediaFile, new MediaStream { MediaFileId = mediaFile.Id, Index = 0, Type = MediaStreamType.Video });
        }
        await context.SaveChangesAsync(Ct);
        return item;
    }

    /// <summary><c>POST /items/{id}/refresh</c> und warten, bis der Job <c>Succeeded</c> ist.</summary>
    public async Task RefreshItemAsync(Guid itemId)
    {
        var accepted = await ReadAsync<JobAccepted>(await SendAsync(HttpMethod.Post, $"/items/{itemId}/refresh"), HttpStatusCode.Accepted);
        await WaitForJobAsync(accepted.JobId);
    }

    public async Task<Job> WaitForJobAsync(Guid id, params JobState[] states)
    {
        if (states.Length == 0)
            states = [JobState.Succeeded];
        var deadline = DateTime.UtcNow + Wait;
        while (true)
        {
            await using var context = await ContextAsync();
            var job = await context.Jobs.AsNoTracking().SingleAsync(j => j.Id == id, Ct);
            if (states.Contains(job.State))
                return job;
            if (job.State is JobState.Failed or JobState.Succeeded or JobState.Interrupted || DateTime.UtcNow > deadline)
                Assert.Fail($"Job {job.Kind} {id} is {job.State} ({job.Error}), expected {string.Join("/", states)}\n{host.Messages}");
            await Task.Delay(20, Ct);
        }
    }

    /// <summary>Wartet, bis kein Job der Art mehr wartet oder läuft.</summary>
    public async Task WaitForIdleAsync(string kind)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (true)
        {
            await using var context = await ContextAsync();
            if (!await context.Jobs.AnyAsync(j => j.Kind == kind && (j.State == JobState.Queued || j.State == JobState.Running), Ct))
                return;
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"Jobs {kind} still active\n{host.Messages}");
            await Task.Delay(20, Ct);
        }
    }

    public async Task<Guid> AddUserAsync(UserRole role = UserRole.User)
    {
        await using var context = await ContextAsync();
        var name = "u" + Guid.NewGuid().ToString("N")[..8];
        var user = new User { Name = name, NameKey = User.NormalizeName(name), Role = role, CreatedAt = DateTimeOffset.UtcNow };
        context.Users.Add(user);
        await context.SaveChangesAsync(Ct);
        return user.Id;
    }

    public static string Shows => VideoTypeNames.Shows;

    public static string Movies => VideoTypeNames.Movies;

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await host.DisposeAsync();
        db.Dispose();
    }
}
