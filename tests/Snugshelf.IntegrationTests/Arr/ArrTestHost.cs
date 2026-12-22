using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.Integrations.Arr;
using Snugshelf.Integrations.Sync;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Libraries;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Arr;

/// <summary>
/// A host with <see cref="FakeArrHandler"/> as the *arr HTTP handler, a test admin row (audit FK) and helpers for the
/// *arr API (instances, targets, libraries without any instance link, webhook). Used by the tests in this folder.
/// </summary>
internal sealed class ArrTestHost : IAsyncDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly TestDatabase db;

    private readonly bool ownsDatabase;

    private ArrTestHost(TestDatabase db, TestHost host, FakeArrHandler arr, bool ownsDatabase = true)
    {
        this.db = db;
        this.ownsDatabase = ownsDatabase;
        Host = host;
        Arr = arr;
        Client = host.CreateClient();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public TestHost Host { get; }

    public FakeArrHandler Arr { get; }

    public Guid AdminId { get; } = Guid.CreateVersion7();

    public HttpClient Client { get; }

    /// <summary>
    /// The library sync loop stays frozen unless <paramref name="librarySync"/> is set, so its first run never rewrites
    /// seeded <c>ExternalHolding</c> rows or adds calls to <see cref="FakeArrHandler"/> (D148).
    /// </summary>
    public static async Task<ArrTestHost> StartAsync(
        DatabaseKind kind, PostgresFixture postgres, Action<IServiceCollection>? configure = null, bool librarySync = false)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        try
        {
            return await StartOnAsync(db, configure, librarySync, ownsDatabase: true);
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Like <see cref="StartAsync"/> on an existing database (the migration harness); the database stays the caller's
    /// unless <paramref name="ownsDatabase"/> is set.
    /// </summary>
    public static async Task<ArrTestHost> StartOnAsync(
        TestDatabase db, Action<IServiceCollection>? configure = null, bool librarySync = false, bool ownsDatabase = false)
    {
        ArgumentNullException.ThrowIfNull(db);
        var arr = new FakeArrHandler();
        var host = await db.StartHostAsync(services =>
        {
            services.AddTestAuth();
            services.AddHttpClient(ArrApi.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => arr);
            if (!librarySync)
                services.Configure<ArrLibrarySyncOptions>(o => o.PollInterval = TimeSpan.FromDays(40));
            configure?.Invoke(services);
        }, Ct);
        if (host.ExitCode != ExitCodes.Ok)
        {
            var messages = host.Messages;
            await host.DisposeAsync();
            Assert.Fail(messages);
        }
        var running = new ArrTestHost(db, host, arr, ownsDatabase);
        await running.AddAdminAsync();
        return running;
    }

    /// <summary>Ordner unter dem Test-Root, steht für das, was *arr unter <c>/tv</c> bzw. <c>/movies</c> sieht.</summary>
    public string Folder(string name)
    {
        var path = Path.Combine(db.Root, "media", name);
        Directory.CreateDirectory(path);
        return path;
    }

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null, Guid? userId = null)
    {
        var request = new HttpRequestMessage(method, "/api/v1" + url) { Content = body is null ? null : JsonContent.Create(body, options: Json) };
        request.Headers.Authorization = userId is { } id ? TestAuth.User(id) : TestAuth.Admin(AdminId);
        return Client.SendAsync(request, Ct);
    }

    public async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        ArgumentNullException.ThrowIfNull(response);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{response.StatusCode}: {text}");
        return JsonSerializer.Deserialize<T>(text, Json)!;
    }

    public static async Task<(HttpStatusCode Status, string Code)> ProblemAsync(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var text = await response.Content.ReadAsStringAsync(Ct);
        using var document = JsonDocument.Parse(text);
        return (response.StatusCode, document.RootElement.GetProperty("code").GetString()!);
    }

    public Task<HttpResponseMessage> HookAsync(Guid instanceId, string? secret, string payload)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/hooks/arr/{instanceId}")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        if (secret is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("arr:" + secret)));
        return Client.SendAsync(request, Ct);
    }

    public Task<ArrInstanceCreated> CreateInstanceAsync(ArrKind kind, params ArrMapping[] mappings) =>
        CreateInstanceAtAsync(kind, kind == ArrKind.Sonarr ? "sonarr.test" : "radarr.test", mappings);

    /// <summary>An instance at <c>http://{host}</c> (Sonarr under the URL prefix <c>/base</c> when the host is <c>sonarr.test</c>).</summary>
    public async Task<ArrInstanceCreated> CreateInstanceAtAsync(ArrKind kind, string host, params ArrMapping[] mappings)
    {
        var url = host == "sonarr.test" ? "http://sonarr.test/base" : $"http://{host}";
        return await ReadAsync<ArrInstanceCreated>(await SendAsync(HttpMethod.Post, "/integrations/arr",
            new { kind, name = host, baseUrl = url, apiKey = FakeArrHandler.ApiKey, pathMappings = mappings }), HttpStatusCode.Created);
    }

    /// <summary>
    /// A standard request target on the profile and root folder of the top-level fixtures (Radarr 6 and <c>/movies</c>,
    /// Sonarr 4 and <c>/tv</c>); a target makes the built-in request backend of the kind active (decision 15).
    /// </summary>
    public async Task<Guid> CreateTargetAsync(Guid instanceId, ArrKind kind)
    {
        object body = kind == ArrKind.Radarr
            ? new { name = "HD", qualityProfileId = 6, rootFolderPath = "/movies" }
            : new { name = "HD", qualityProfileId = 4, rootFolderPath = "/tv" };
        return (await ReadAsync<ArrRequestTargetView>(await SendAsync(HttpMethod.Post, $"/integrations/arr/{instanceId}/targets", body), HttpStatusCode.Created)).Id;
    }

    /// <summary>A library without any *arr link (D145): instances find it through the kind of its type.</summary>
    public async Task<LibraryView> CreateLibraryAsync(string type, params string[] folders)
    {
        var response = await SendAsync(HttpMethod.Post, "/libraries", new { name = type + Guid.NewGuid().ToString("N")[..4], type, folders });
        return await ReadAsync<LibraryView>(response, HttpStatusCode.Created);
    }

    public async Task<SnugshelfDbContext> ContextAsync() =>
        await Host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);

    public async Task<List<Job>> ScanJobsAsync()
    {
        await using var context = await ContextAsync();
        return await context.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.Scan).ToListAsync(Ct);
    }

    /// <summary>Der Test-Admin als Zeile, damit das Audit (FK <c>ActorId</c>) auf ihn zeigen kann.</summary>
    private async Task AddAdminAsync()
    {
        await using var context = await ContextAsync();
        context.Users.Add(new User { Id = AdminId, Name = "admin", NameKey = User.NormalizeName("admin"), Role = UserRole.Admin, CreatedAt = DateTimeOffset.UtcNow });
        await context.SaveChangesAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Host.DisposeAsync();
        if (ownsDatabase)
            db.Dispose();
    }
}

/// <summary>A path mapping as the API takes it (<c>From</c> = *arr path, <c>To</c> = Snugshelf path).</summary>
internal sealed record ArrMapping(string From, string To);
