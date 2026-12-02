using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.IntegrationTests.LiveTv.Play;

/// <summary>
/// Gives every request a client address before the host pipeline runs (the TestServer sets none, which counts as remote):
/// loopback, or the address in <see cref="Header"/>. Register with <see cref="AddTo"/> in a host's service callback.
/// </summary>
internal sealed class ClientAddressFilter : IStartupFilter
{
    public const string Header = "X-Test-Client-Ip";

    public static void AddTo(IServiceCollection services) => services.AddSingleton<IStartupFilter, ClientAddressFilter>();

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((HttpContext context, RequestDelegate inner) =>
        {
            context.Connection.RemoteIpAddress = context.Request.Headers.TryGetValue(Header, out var value) && IPAddress.TryParse(value, out var address)
                ? address
                : IPAddress.Loopback;
            return inner(context);
        });
        next(app);
    };
}
