using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.DeviceCodes;

namespace Snugshelf.IntegrationTests.DeviceCodes;

/// <summary>
/// <see cref="AuthHost"/> with the users alice (user), bob (user) and root (admin), all signed in, and helpers for the
/// device code routes. The TV starts and polls from <see cref="Tv"/>, the people approve from <see cref="Browser"/>.
/// </summary>
internal sealed class DeviceCodeRig : IAsyncDisposable
{
    public const string Password = "correct horse battery";

    public static readonly IPAddress Tv = IPAddress.Parse("203.0.113.10");
    public static readonly IPAddress Browser = IPAddress.Parse("198.51.100.20");

    private DeviceCodeRig(AuthHost host, SaveHook hook) => (Host, Hook) = (host, hook);

    public AuthHost Host { get; }

    public SaveHook Hook { get; }

    public User Alice { get; private set; } = null!;

    public User Bob { get; private set; } = null!;

    public User Root { get; private set; } = null!;

    public AuthTokens AliceTokens { get; private set; } = null!;

    public AuthTokens BobTokens { get; private set; } = null!;

    public AuthTokens RootTokens { get; private set; } = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<DeviceCodeRig> StartAsync(DatabaseKind kind, PostgresFixture postgres, Action<IServiceCollection>? extra = null,
        params (string Key, string? Value)[] settings)
    {
        var hook = new SaveHook();
        var host = await AuthHost.StartAsync(kind, postgres, Ct, s =>
        {
            hook.Use(s);
            extra?.Invoke(s);
        }, settings);
        var rig = new DeviceCodeRig(host, hook);
        rig.Alice = await host.CreateUserAsync("alice", Password, UserRole.User, Ct);
        rig.Bob = await host.CreateUserAsync("bob", Password, UserRole.User, Ct);
        rig.Root = await host.CreateUserAsync("root", Password, UserRole.Admin, Ct);
        rig.AliceTokens = await host.LoginAsync("alice", Password, Ct);
        rig.BobTokens = await host.LoginAsync("bob", Password, Ct);
        rig.RootTokens = await host.LoginAsync("root", Password, Ct);
        return rig;
    }

    public Task<HttpResponseMessage> StartResponseAsync(IPAddress from, object? body = null, string path = "/api/v1/auth/device-code") =>
        Host.SendAnonymousAsync(HttpMethod.Post, path, from, Ct,
            body ?? new { deviceName = "Living room TV", platform = "android-tv", appVersion = "2.1.0" });

    public async Task<DeviceCodeStarted> StartCodeAsync(IPAddress? from = null)
    {
        using var response = await StartResponseAsync(from ?? Tv);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DeviceCodeStarted>(AuthHost.Json, Ct))!;
    }

    public Task<HttpResponseMessage> PollAsync(string deviceCode, IPAddress? from = null) =>
        Host.SendAnonymousAsync(HttpMethod.Post, "/api/v1/auth/device-code/token", from ?? Tv, Ct, new { deviceCode });

    /// <summary><c>lookup</c>, <c>approve</c> or <c>deny</c> with <paramref name="accessToken"/>.</summary>
    public Task<HttpResponseMessage> UserCodeAsync(string action, string accessToken, string userCode, IPAddress? from = null) =>
        Host.SendJsonAsync(HttpMethod.Post, "/api/v1/auth/device-code/" + action, accessToken, new { userCode }, Ct, from ?? Browser);

    public async Task ApproveAsync(string accessToken, string userCode)
    {
        using var response = await UserCodeAsync("approve", accessToken, userCode);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    /// <summary>Status and problem code of a response.</summary>
    public static async Task<(HttpStatusCode Status, string? Code)> OutcomeAsync(HttpResponseMessage response) =>
        (response.StatusCode, await AuthHost.CodeAsync(response, Ct));

    public async Task<DeviceCode> CodeRowAsync(string deviceCode)
    {
        var hash = AuthService.HashToken(deviceCode);
        await using var db = await Host.DbAsync(Ct);
        return await db.DeviceCodes.AsNoTracking().SingleAsync(c => c.DeviceCodeHash == hash, Ct);
    }

    public async Task<List<(SecurityAudit Row, JsonObject Detail)>> AuditsAsync(SecurityAuditKind kind)
    {
        await using var db = await Host.DbAsync(Ct);
        var rows = await db.SecurityAudits.AsNoTracking().Where(a => a.Kind == kind).ToListAsync(Ct);
        return [.. rows.OrderBy(r => r.At).Select(r => (r, (JsonObject)JsonNode.Parse(r.Detail)!))];
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();

    /// <summary>
    /// Runs <see cref="Arm"/>'s action once inside the next save that matches its filter, before it reaches the database:
    /// at the start of the caller's own transaction around the save (sign-ins), else at the save itself. Inside an open
    /// transaction the action's request would wait for the write lock of SQLite that the first request holds.
    /// </summary>
    internal sealed class SaveHook : SaveChangesInterceptor, IDbTransactionInterceptor
    {
        private (Func<DbContext, bool> Filter, Func<Task> Action)? _armed;
        private readonly Lock _sync = new();

        public void Use(IServiceCollection services) =>
            services.AddSingleton<IDbContextFactory<SnugshelfDbContext>>(sp => new SnugshelfDbContextFactory(
                sp.GetRequiredService<IDatabaseProvider>(), sp.GetRequiredService<ILoggerFactory>(), b => b.AddInterceptors(new ForbiddenSqlGuard(), this)));

        public void Arm(Func<DbContext, bool> filter, Func<Task> action)
        {
            lock (_sync)
                _armed = (filter, action);
        }

        /// <summary>A redemption: it adds the new device and changes the device code.</summary>
        public static bool IsRedemption(DbContext db) =>
            db.ChangeTracker.Entries<Device>().Any(e => e.State == EntityState.Added)
            && db.ChangeTracker.Entries<DeviceCode>().Any(e => e.State == EntityState.Modified);

        /// <summary>An approval: it sets <c>ApprovedBy</c> of a device code.</summary>
        public static bool IsApproval(DbContext db) =>
            db.ChangeTracker.Entries<DeviceCode>().Any(e => e.State == EntityState.Modified && e.Property(c => c.ApprovedBy).IsModified);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(eventData);
            await RunIfArmedAsync(eventData.Context);
            return result;
        }

        public async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(eventData);
            await RunIfArmedAsync(eventData.Context);
            return result;
        }

        private async Task RunIfArmedAsync(DbContext? context)
        {
            Func<Task>? action = null;
            lock (_sync)
            {
                if (context is not null && _armed is { } armed && armed.Filter(context))
                {
                    action = armed.Action;
                    _armed = null;
                }
            }
            if (action is not null)
                await action();
        }
    }
}
