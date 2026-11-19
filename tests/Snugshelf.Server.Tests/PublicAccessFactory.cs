using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.Server.Tests;

/// <summary>
/// Host für die T9-Tests: eigene Einstellungen, Test-Anmeldung, wählbare Client-Adresse (<see cref="RemoteHeader"/>,
/// der TestServer kennt keine) und optional ein eigenes <c>wwwroot</c>.
/// </summary>
public sealed class PublicAccessFactory(
    IReadOnlyDictionary<string, string?>? settings = null,
    Action<IServiceCollection>? services = null,
    string? webRoot = null) : SnugshelfFactory
{
    /// <summary>Setzt <c>Connection.RemoteIpAddress</c>, bevor die Pipeline des Hosts läuft (also vor den Forwarded-Headern).</summary>
    public const string RemoteHeader = "X-Test-Remote-Ip";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        if (settings is not null)
            builder.ConfigureAppConfiguration(c => c.AddInMemoryCollection(settings));
        if (webRoot is not null)
            builder.UseWebRoot(webRoot);
    }

    protected override void ConfigureTestServices(IServiceCollection services1)
    {
        services1.AddTestAuth();
        services1.AddSingleton<IStartupFilter, RemoteAddressFilter>();
        services?.Invoke(services1);
    }

    public HttpClient CreateClientFrom(string remote)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(RemoteHeader, remote);
        return client;
    }

    private sealed class RemoteAddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((HttpContext context, RequestDelegate inner) =>
            {
                if (context.Request.Headers.TryGetValue(RemoteHeader, out var value) && IPAddress.TryParse(value, out var address))
                    context.Connection.RemoteIpAddress = address;
                return inner(context);
            });
            next(app);
        };
    }
}
