using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Http;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Startup;

namespace Snugshelf.IntegrationTests.Auth;

/// <summary>
/// Echter Host mit echter Anmeldung auf einer frischen DB, mit Fake-Clock (ab jetzt) und großzügiger Policy
/// <c>auth</c>. <see cref="RestartAsync"/> startet einen neuen Host auf derselben DB und denselben Schlüsseln.
/// <see cref="StartWithSystemClockAsync"/> läuft mit der echten Uhr (Benchmarks mit Scheduler und Timern).
/// </summary>
public sealed class AuthHost : IAsyncDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly TestDatabase _db;
    private readonly (string Key, string? Value)[] _settings;
    private readonly Action<IServiceCollection>? _extra;
    private readonly bool _systemClock;

    private AuthHost(TestDatabase db, (string Key, string? Value)[] settings, Action<IServiceCollection>? extra, FakeTimeProvider clock, bool systemClock)
    {
        _db = db;
        _settings = settings;
        _extra = extra;
        _systemClock = systemClock;
        Clock = clock;
    }

    /// <summary>Uhr des Hosts. Nach <see cref="StartWithSystemClockAsync"/> ohne Wirkung (der Host nutzt die Systemuhr).</summary>
    public FakeTimeProvider Clock { get; }

    public TestHost Host { get; private set; } = null!;

    public HttpClient Client { get; private set; } = null!;

    public TestDatabase Database => _db;

    public static Task<AuthHost> StartAsync(DatabaseKind kind, PostgresFixture postgres, CancellationToken cancellationToken,
        Action<IServiceCollection>? extra = null, params (string Key, string? Value)[] settings) =>
        CreateAsync(kind, postgres, cancellationToken, extra, settings, systemClock: false);

    /// <summary>Wie <see cref="StartAsync"/>, aber mit der Systemuhr: Scheduler, Timer und Puffer laufen in Echtzeit.</summary>
    public static Task<AuthHost> StartWithSystemClockAsync(DatabaseKind kind, PostgresFixture postgres, CancellationToken cancellationToken,
        Action<IServiceCollection>? extra = null, params (string Key, string? Value)[] settings) =>
        CreateAsync(kind, postgres, cancellationToken, extra, settings, systemClock: true);

    private static async Task<AuthHost> CreateAsync(DatabaseKind kind, PostgresFixture postgres, CancellationToken cancellationToken,
        Action<IServiceCollection>? extra, (string Key, string? Value)[] settings, bool systemClock)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, cancellationToken);
        var host = new AuthHost(db, settings, extra, new FakeTimeProvider(SnugshelfDbContext.TruncateToMicroseconds(DateTimeOffset.UtcNow)), systemClock);
        await host.StartHostAsync(cancellationToken);
        return host;
    }

    private async Task StartHostAsync(CancellationToken cancellationToken)
    {
        Host = await _db.StartHostAsync(s =>
        {
            if (!_systemClock)
                s.AddSingleton<TimeProvider>(Clock);
            s.Configure<RateLimitOptions>(o => o.Auth.PermitLimit = 1000);
            ClientAddressFilter.AddHeaderOnlyTo(s);
            _extra?.Invoke(s);
        }, cancellationToken, _settings);
        Assert.True(Host.ExitCode == ExitCodes.Ok, Host.Messages);
        Client = Host.CreateClient();
    }

    /// <summary>Neuer Host auf derselben DB (Speicher leer: Cache, Reuse-Intervall, Setup-Token).</summary>
    public async Task RestartAsync(CancellationToken cancellationToken)
    {
        await StopAsync();
        await StartAgainAsync(cancellationToken);
    }

    /// <summary>Stoppt den Host (Start-Lock frei), z. B. für ein CLI für den gestoppten Server. Danach <see cref="StartAgainAsync"/>.</summary>
    public async Task StopAsync()
    {
        Client.Dispose();
        await Host.DisposeAsync();
    }

    /// <summary>Neuer Host auf derselben DB nach <see cref="StopAsync"/>.</summary>
    public Task StartAgainAsync(CancellationToken cancellationToken) => StartHostAsync(cancellationToken);

    public T Service<T>() where T : notnull => Host.Services.GetRequiredService<T>();

    public async Task<SnugshelfDbContext> DbAsync(CancellationToken cancellationToken) =>
        await Service<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(cancellationToken);

    /// <summary>Legt einen User direkt in der DB an (Anlegen über die API kommt mit T11).</summary>
    public async Task<User> CreateUserAsync(string name, string password, UserRole role, CancellationToken cancellationToken)
    {
        var user = new User
        {
            Name = name,
            NameKey = User.NormalizeName(name),
            PasswordHash = Service<IPasswordHasher>().Hash(password),
            Role = role,
            CreatedAt = _systemClock ? DateTimeOffset.UtcNow : Clock.GetUtcNow(),
        };
        await using var db = await DbAsync(cancellationToken);
        db.Users.Add(user);
        await db.SaveChangesAsync(cancellationToken);
        return user;
    }

    public Task<HttpResponseMessage> LoginResponseAsync(string name, string password, Guid? deviceId, CancellationToken cancellationToken) =>
        Client.PostAsJsonAsync("/api/v1/auth/login", new { username = name, password, deviceId, deviceName = "Test", platform = "test" }, cancellationToken);

    public async Task<AuthTokens> LoginAsync(string name, string password, CancellationToken cancellationToken, Guid? deviceId = null)
    {
        using var response = await LoginResponseAsync(name, password, deviceId, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AuthTokens>(Json, cancellationToken))!;
    }

    public Task<HttpResponseMessage> RefreshResponseAsync(string refreshToken, CancellationToken cancellationToken) =>
        Client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken }, cancellationToken);

    public async Task<AuthTokens> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        using var response = await RefreshResponseAsync(refreshToken, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AuthTokens>(Json, cancellationToken))!;
    }

    /// <summary>
    /// Ein Request mit Access-Token. <c>/admin/notices</c> verlangt die Rolle admin, <c>logout</c> nur eine Anmeldung.
    /// <paramref name="from"/> sets the client address (without it the request has none, like the TestServer).
    /// </summary>
    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string accessToken, CancellationToken cancellationToken,
        IPAddress? from = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (from is not null)
            ClientAddressFilter.SetOn(request, from);
        return await Client.SendAsync(request, cancellationToken);
    }

    /// <summary>Ein Request mit Access-Token und JSON-Body, optional from a client address.</summary>
    public async Task<HttpResponseMessage> SendJsonAsync(HttpMethod method, string path, string accessToken, object body, CancellationToken cancellationToken,
        IPAddress? from = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body, options: Json) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (from is not null)
            ClientAddressFilter.SetOn(request, from);
        return await Client.SendAsync(request, cancellationToken);
    }

    /// <summary>A request without sign-in from a client address, with an optional JSON body.</summary>
    public async Task<HttpResponseMessage> SendAnonymousAsync(HttpMethod method, string path, IPAddress from, CancellationToken cancellationToken,
        object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
            request.Content = JsonContent.Create(body, options: Json);
        ClientAddressFilter.SetOn(request, from);
        return await Client.SendAsync(request, cancellationToken);
    }

    /// <summary>Einstellungen für einen CLI-Befehl auf derselben DB und denselben Ordnern.</summary>
    public IConfiguration CliConfiguration() =>
        new ConfigurationBuilder().AddInMemoryCollection(_db.Settings(
            ("Paths:Config", Path.Combine(_db.Root, "config")),
            ("Paths:Cache", Path.Combine(_db.Root, "cache")),
            ("Paths:Transcode", Path.Combine(_db.Root, "transcode")))).Build();

    /// <summary>Status eines geschützten Admin-Endpunkts mit diesem Token.</summary>
    public async Task<HttpStatusCode> ProbeAdminAsync(string accessToken, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/admin/notices", accessToken, cancellationToken);
        return response.StatusCode;
    }

    public static async Task<string?> CodeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrEmpty(body))
            return null;
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Host.DisposeAsync();
        _db.Dispose();
    }
}
