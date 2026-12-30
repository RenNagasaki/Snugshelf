using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog.Events;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Settings;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.IntegrationTests.Addons.FirstParty;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Http;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Downloads;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Tests.Addons.Downloads;

namespace Snugshelf.IntegrationTests.Addons.Loading;

/// <summary>
/// What the host gives <c>snugshelf.tmdb</c> by its id, proven with the throwaway addon <see cref="KeyedClientAddon"/> under that
/// id: the setting <c>api-key</c> with its old name, the client <c>images</c>, and no key in any log line or answer.
/// </summary>
public sealed class FirstPartyClientTests(PostgresFixture postgres)
{
    private const string Id = ReservedProviders.TmdbAddonId;
    private const string OtherId = "snugshelf.reels";
    private const string NewName = "Addons:" + Id + ":api-key";
    private const string OldName = "Metadata:TmdbApiKey";
    private const string Key = "k3y0f0ld";
    private const string NewKey = "k3y0fn3w";
    private const string ImageHost = "images.example.org";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonObject Contributes => new()
    {
        ["settings"] = new JsonArray("api-key"),
        ["endpoints"] = new JsonArray("GET key", "GET fetch"),
    };

    private async Task<ItemHost> StartAsync(DatabaseKind kind, string id, Func<string, (string Key, string? Value)[]> settings,
        Action<IServiceCollection>? services = null)
    {
        var first = await FirstPartyHost.CreateAsync(kind, postgres);
        var bundle = FirstPartyRulesTests.Bundle(first, id, typeof(KeyedClientAddon), Contributes, "{}", "{}", alone: true);
        return await first.StartAsync(bundle, s =>
        {
            // The real image handler again, TestHost took it off the network.
            s.AddAddonImageClients();
            services?.Invoke(s);
        }, settings(first.Db.Root));
    }

    private static async Task<string?> KeyAsync(ItemHost host, string id = Id) =>
        (await host.ReadAsync<KeyedClientAddon.KeyAnswer>(await host.AddonAsync(HttpMethod.Get, id, "key"))).Key;

    private static async Task<KeyedClientAddon.FetchAnswer> FetchAsync(ItemHost host, string client, string address) =>
        await host.ReadAsync<KeyedClientAddon.FetchAnswer>(
            await host.AddonAsync(HttpMethod.Get, Id, $"fetch?client={client}&address={Uri.EscapeDataString(address)}"));

    private static string KeyFile(string root, string name, string key)
    {
        var path = Path.Combine(root, name);
        File.WriteAllText(path, key + "\n");
        return path;
    }

    private static readonly IReadOnlyDictionary<string, (Func<string, (string, string?)[]> Settings, string? Expected)> KeyCases =
        new Dictionary<string, (Func<string, (string, string?)[]>, string?)>
        {
            ["none"] = (_ => [], null),
            ["old name"] = (_ => [(OldName, Key)], Key),
            ["old name as file"] = (root => [(OldName + "_FILE", KeyFile(root, "old", Key))], Key),
            ["new name"] = (_ => [(NewName, NewKey)], NewKey),
            ["new name as file"] = (root => [(NewName + "_FILE", KeyFile(root, "new", NewKey))], NewKey),
            ["both names"] = (_ => [(OldName, Key), (NewName, NewKey)], NewKey),
            ["both names as files"] = (root => [(OldName + "_FILE", KeyFile(root, "old", Key)), (NewName + "_FILE", KeyFile(root, "new", NewKey))], NewKey),
            ["blank new name"] = (_ => [(OldName, Key), (NewName, "")], Key),
        };

    public static TheoryData<DatabaseKind, string> KeyCaseNames()
    {
        var data = new TheoryData<DatabaseKind, string>();
        foreach (var kind in (DatabaseKind[])[DatabaseKind.Postgres, DatabaseKind.Sqlite])
        {
            foreach (var name in KeyCases.Keys)
                data.Add(kind, name);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(KeyCaseNames))]
    public async Task The_key_comes_from_the_new_name_and_else_from_the_old_one(DatabaseKind kind, string name)
    {
        var (settings, expected) = KeyCases[name];

        await using var host = await StartAsync(kind, Id, settings);

        Assert.Equal(expected, await KeyAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Another_addon_never_gets_the_old_name(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, OtherId, _ => [(OldName, Key)]);

        Assert.Null(await KeyAsync(host, OtherId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_key_the_addon_refuses_is_not_repeated_in_the_reason_the_notice_the_log_or_the_admin_list(DatabaseKind kind)
    {
        const string refused = KeyedClientAddon.RefusedPrefix + "5ecret";
        await using var host = await StartAsync(kind, Id, _ => [(OldName, refused), ("Logging:MinimumLevel", "Debug")]);

        var state = await AddonFixtures.StateAsync(host.Db, Id);
        Assert.Equal((AddonStatus.Failed, "setting 'api-key': the value is invalid: this key cannot be used"), (state.Status, state.Reason));
        Assert.Equal($"Addon {Id} was not loaded: {state.Reason}", Assert.Single(await host.NoticesAsync(AddonErrors.LoadFailed)).Message);
        Assert.DoesNotContain(refused, await (await host.SendAsync(HttpMethod.Get, "/addons")).Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.DoesNotContain(host.Host.Logs.RenderedWithProperties(), l => l.Contains(refused, StringComparison.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_request_lines_of_an_addon_client_and_its_key_stay_out_of_the_log_at_debug(DatabaseKind kind)
    {
        await using var web = await RedirectingServer.StartAsync();
        await using var host = await StartAsync(kind, Id, _ => [(OldName, Key), ("Logging:MinimumLevel", "Debug")]);

        // The addon appends its key to the address, as a provider with the key in the address does.
        var answer = await FetchAsync(host, "api", $"http://127.0.0.1:{web.Port}/to/");
        var failed = await FetchAsync(host, "api", $"http://127.0.0.1:{RedirectingServer.ClosedPort()}/to/");

        Assert.Equal((200, nameof(HttpRequestException)), (answer.Status, failed.Failure));
        Assert.Equal(["/to/" + Key], web.Paths);
        Assert.DoesNotContain(host.Host.Logs.RenderedWithProperties(), l => l.Contains(Key, StringComparison.Ordinal));
        Assert.DoesNotContain(host.Host.Logs.Events, e => e.Level < LogEventLevel.Warning
            && e.Properties.TryGetValue("SourceContext", out var source) && source.ToString().Contains("System.Net.Http.HttpClient", StringComparison.Ordinal));
        Assert.Contains(host.Host.Logs.Events, e => e.Level == LogEventLevel.Debug);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_image_client_hands_a_redirect_to_the_addon_and_other_clients_follow_it(DatabaseKind kind)
    {
        await using var web = await RedirectingServer.StartAsync();
        await using var host = await StartAsync(kind, Id, _ => [], s => s.AddSingleton<IAddonAddressCheck>(new LoopbackCheck()));

        var image = await FetchAsync(host, "images", $"http://{ImageHost}:{web.Port}/from");
        Assert.Equal(302, image.Status);
        Assert.Equal(["/from"], web.Paths);

        var other = await FetchAsync(host, "api", $"http://127.0.0.1:{web.Port}/from");
        Assert.Equal(200, other.Status);
        Assert.Equal(["/from", "/from", "/to"], web.Paths);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_image_client_refuses_a_blocked_address_it_would_connect_to_and_other_clients_do_not(DatabaseKind kind)
    {
        await using var web = await RedirectingServer.StartAsync();
        await using var host = await StartAsync(kind, Id, _ => [],
            s => s.AddSingleton<IAddonAddressCheck>(new FakeAddressCheck().Map(ImageHost, "127.0.0.1")));

        var byName = await FetchAsync(host, "images", $"http://{ImageHost}:{web.Port}/to");
        var byAddress = await FetchAsync(host, "images", $"http://127.0.0.1:{web.Port}/to");

        Assert.Equal((nameof(HttpRequestException), nameof(DownloadRejectedException)), (byName.Failure, byName.Cause));
        Assert.Equal((nameof(HttpRequestException), nameof(DownloadRejectedException)), (byAddress.Failure, byAddress.Cause));
        Assert.Empty(web.Paths);
        Assert.Equal(200, (await FetchAsync(host, "api", $"http://127.0.0.1:{web.Port}/to")).Status);
    }

    /// <summary>Every name is this machine, and loopback is allowed.</summary>
    private sealed class LoopbackCheck : IAddonAddressCheck
    {
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IPAddress>>([IPAddress.Loopback]);

        public bool IsBlocked(IPAddress address) => false;

        public bool IsPrivate(IPAddress address) => false;
    }

    /// <summary>A real server on loopback: <c>/from</c> redirects to <c>/to</c>, everything else answers 200.</summary>
    private sealed class RedirectingServer(WebApplication app, ConcurrentQueue<string> paths) : IAsyncDisposable
    {
        public int Port { get; } = new Uri(app.Urls.Single()).Port;

        public IReadOnlyList<string> Paths => [.. paths];

        public static async Task<RedirectingServer> StartAsync()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            var paths = new ConcurrentQueue<string>();
            app.Run(context =>
            {
                paths.Enqueue(context.Request.Path);
                if (context.Request.Path == "/from")
                    context.Response.Redirect("/to");
                return Task.CompletedTask;
            });
            await app.StartAsync(Ct);
            return new RedirectingServer(app, paths);
        }

        public static int ClosedPort()
        {
            using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        public ValueTask DisposeAsync() => app.DisposeAsync();
    }
}

/// <summary>
/// The setting <c>api-key</c> (a value starting with <see cref="RefusedPrefix"/> is refused), <c>GET key</c> answering it and
/// <c>GET fetch</c> requesting <c>?address=</c> plus the key through the client <c>?client=</c>.
/// </summary>
public sealed class KeyedClientAddon : IAddon
{
    public const string RefusedPrefix = "refused-";

    public sealed record KeyAnswer(string? Key);

    public sealed record FetchAnswer(int? Status, string? Failure, string? Cause);

    public void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddSetting<string?>("api-key", null,
            key => key?.StartsWith(RefusedPrefix, StringComparison.Ordinal) == true ? "this key cannot be used" : null);
        builder.MapGet("key", AddonEndpointPolicy.Api, AddonRateLimit.Api,
            request => Task.FromResult(AddonResult.Json(new KeyAnswer(Key(request)))));
        builder.MapGet("fetch", AddonEndpointPolicy.Api, AddonRateLimit.Api, FetchAsync);
    }

    private static string? Key(AddonRequest request) => request.Services.GetRequiredService<IAddonSettings>().Get<string>("api-key");

    private static async Task<AddonResult> FetchAsync(AddonRequest request)
    {
        var client = request.Services.GetRequiredService<IAddonHttpClients>().Create(request.GetQuery("client")!);
        try
        {
            using var response = await client.GetAsync(new Uri(request.GetQuery("address") + Key(request)), request.RequestAborted);
            return AddonResult.Json(new FetchAnswer((int)response.StatusCode, null, null));
        }
        catch (HttpRequestException e)
        {
            return AddonResult.Json(new FetchAnswer(null, e.GetType().Name, e.InnerException?.GetType().Name));
        }
    }
}
