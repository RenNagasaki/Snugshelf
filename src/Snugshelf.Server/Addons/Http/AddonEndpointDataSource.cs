using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Addons.Http;

/// <summary>
/// The endpoints of the loaded addons below <c>/api/v1/addons/&lt;addonId&gt;/</c> (ADDONS.md 3 "Endpoints"): empty until
/// the registries are sealed, then fixed for the host's lifetime. Each endpoint carries the host's authorization policy
/// and named rate limiter and is excluded from the host's OpenAPI document (the addon's own document is built from the
/// descriptors).
/// </summary>
public sealed class AddonEndpointDataSource(AddonRegistry registry, AddonEndpointInvoker invoker) : EndpointDataSource
{
    public const string Prefix = SnugshelfHost.ApiPrefix + "/addons/";

    private readonly Lock _gate = new();
    private IReadOnlyList<Endpoint>? _endpoints;

    public override IReadOnlyList<Endpoint> Endpoints
    {
        get
        {
            if (!registry.IsSealed)
                return [];
            lock (_gate)
                return _endpoints ??= Build();
        }
    }

    public override IChangeToken GetChangeToken() => registry.IsSealed ? Microsoft.Extensions.FileProviders.NullChangeToken.Singleton : registry.SealedToken;

    private List<Endpoint> Build()
    {
        var endpoints = new List<Endpoint>();
        foreach (var addon in registry.Addons)
        {
            foreach (var descriptor in addon.Contributions.Endpoints)
            {
                var pattern = RoutePatternFactory.Parse(Prefix + addon.Id + "/" + descriptor.Pattern);
                var builder = new RouteEndpointBuilder(context => invoker.InvokeAsync(context, addon, descriptor), pattern, 0)
                {
                    DisplayName = $"addon {addon.Id}: {descriptor}",
                };
                builder.Metadata.Add(new HttpMethodMetadata([descriptor.Method]));
                builder.Metadata.Add(Authorization(descriptor.Policy));
                builder.Metadata.Add(new EnableRateLimitingAttribute(RateLimit(descriptor.RateLimit)));
                builder.Metadata.Add(new ExcludeFromDescriptionAttribute());
                if (descriptor.OperationId(addon.Id) is { } operationId)
                    builder.Metadata.Add(new EndpointNameMetadata(operationId));
                builder.Metadata.Add(descriptor);
                endpoints.Add(builder.Build());
            }
        }
        return endpoints;
    }

    public static AuthorizeAttribute Authorization(AddonEndpointPolicy policy) => policy switch
    {
        AddonEndpointPolicy.Api => new AuthorizeAttribute(),
        AddonEndpointPolicy.Admin => new AuthorizeAttribute(SnugshelfAuth.AdminPolicy),
        AddonEndpointPolicy.Interactive => new AuthorizeAttribute(SnugshelfAuth.InteractivePolicy),
        _ => throw new ArgumentOutOfRangeException(nameof(policy), policy, null),
    };

    public static string RateLimit(AddonRateLimit rateLimit) => rateLimit switch
    {
        AddonRateLimit.Api => RateLimitPolicies.Api,
        AddonRateLimit.Auth => RateLimitPolicies.Auth,
        AddonRateLimit.Media => RateLimitPolicies.Media,
        AddonRateLimit.Hooks => RateLimitPolicies.Hooks,
        AddonRateLimit.Search => RateLimitPolicies.Search,
        _ => throw new ArgumentOutOfRangeException(nameof(rateLimit), rateLimit, null),
    };
}

/// <summary>Runs one addon endpoint: builds the <see cref="AddonRequest"/>, calls the handler, writes the <see cref="AddonResult"/>.</summary>
public sealed class AddonEndpointInvoker(IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json, AddonResultWriter answers)
{
    public async Task InvokeAsync(HttpContext context, LoadedAddon addon, AddonEndpointDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(addon);
        ArgumentNullException.ThrowIfNull(descriptor);
        if (SnugshelfClaims.UserId(context.User) is not { } userId)
        {
            await ApiProblem.WriteAsync(context, StatusCodes.Status401Unauthorized, ProblemCodes.Unauthorized, "Not signed in.").ConfigureAwait(false);
            return;
        }
        await using var scope = addon.Services.CreateAsyncScope();
        var request = new HttpAddonRequest(context, userId, SnugshelfClaims.IsAdmin(context.User), scope.ServiceProvider, json.Value.SerializerOptions);
        var answer = await answers.CallAsync(context, addon, $"endpoint {descriptor}", legacy: false, () => descriptor.Handler(request)).ConfigureAwait(false);
        await answer.ExecuteAsync(context).ConfigureAwait(false);
    }

    private sealed class HttpAddonRequest(HttpContext context, Guid userId, bool isAdmin, IServiceProvider services, JsonSerializerOptions options)
        : AddonRequest
    {
        public override IReadOnlyDictionary<string, string> RouteValues { get; } = HttpRequestValues.Route(context.Request);

        public override Guid UserId => userId;

        public override bool IsAdmin => isAdmin;

        public override Snugshelf.Addons.Abstractions.Items.AddonViewer Viewer => new(userId, isAdmin);

        public override string Language { get; } = RequestLanguage.From(context.Request);

        public override IServiceProvider Services => services;

        public override CancellationToken RequestAborted => context.RequestAborted;

        public override IReadOnlyList<string> GetQueryValues(string name) => HttpRequestValues.Query(context.Request, name);

        public override async ValueTask<T?> ReadJsonAsync<T>() where T : default
        {
            if (context.Request.ContentLength == 0)
                return default;
            using var buffer = new MemoryStream();
            await context.Request.Body.CopyToAsync(buffer, context.RequestAborted).ConfigureAwait(false);
            if (buffer.Length == 0)
                return default;
            buffer.Position = 0;
            return await JsonSerializer.DeserializeAsync<T>(buffer, options, context.RequestAborted).ConfigureAwait(false);
        }
    }
}

/// <summary>Registration of the addon endpoints in the host's routing.</summary>
public static class AddonEndpoints
{
    public static IEndpointRouteBuilder MapSnugshelfAddons(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.DataSources.Add(endpoints.ServiceProvider.GetRequiredService<AddonEndpointDataSource>());
        return endpoints;
    }
}
