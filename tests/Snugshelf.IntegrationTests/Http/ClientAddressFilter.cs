using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.IntegrationTests.Http;

/// <summary>
/// Gives every request a client address before the host pipeline runs (the TestServer sets none, which counts as remote):
/// the address in <see cref="Header"/>, else loopback (<see cref="AddTo"/>) or none (<see cref="AddHeaderOnlyTo"/>).
/// Register in a host's service callback.
/// </summary>
internal sealed class ClientAddressFilter(bool loopbackWithoutHeader) : IStartupFilter
{
    public const string Header = "X-Test-Client-Ip";

    public static void AddTo(IServiceCollection services) => services.AddSingleton<IStartupFilter>(new ClientAddressFilter(true));

    /// <summary>Only requests with <see cref="Header"/> get an address; the others keep none (remote, partition <c>unknown</c>).</summary>
    public static void AddHeaderOnlyTo(IServiceCollection services) => services.AddSingleton<IStartupFilter>(new ClientAddressFilter(false));

    public static void SetOn(HttpRequestMessage request, IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(address);
        request.Headers.Add(Header, address.ToString());
    }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((HttpContext context, RequestDelegate inner) =>
        {
            if (context.Request.Headers.TryGetValue(Header, out var value) && IPAddress.TryParse(value, out var address))
                context.Connection.RemoteIpAddress = address;
            else if (loopbackWithoutHeader)
                context.Connection.RemoteIpAddress = IPAddress.Loopback;
            return inner(context);
        });
        next(app);
    };
}
