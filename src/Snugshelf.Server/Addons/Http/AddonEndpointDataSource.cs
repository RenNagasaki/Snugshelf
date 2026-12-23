using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Core.Problems;
using Snugshelf.Data.Addons;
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
public sealed class AddonEndpointInvoker(IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json, AddonFailureGuard guard)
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
        AddonResult result;
        try
        {
            result = await descriptor.Handler(request).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            await ApiProblem.WriteAsync(context, StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "The body is no valid JSON for this endpoint.",
                text: ProblemText.Of("problems.request.invalid.addons_body_json")).ConfigureAwait(false);
            return;
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            return;
        }
        catch (AddonFailureException)
        {
            throw;
        }
#pragma warning disable CA1031 // A throwing addon endpoint answers 500 and is reported with the addon id.
        catch (Exception e)
#pragma warning restore CA1031
        {
            guard.Report(addon.Id, $"endpoint {descriptor}", e);
            await ApiProblem.Create(StatusCodes.Status500InternalServerError, ProblemCodes.InternalError, "The addon endpoint failed.",
                text: ProblemText.Of("problems.server.internal_error.addons_endpoint_failed"), extensions: AddonErrors.Concerning(addon.Id))
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }
        await WriteAsync(context, addon.Id, result).ConfigureAwait(false);
    }

    private async Task WriteAsync(HttpContext context, string addonId, AddonResult result)
    {
        switch (result)
        {
            case AddonJsonResult value:
                context.Response.StatusCode = value.StatusCode;
                await context.Response.WriteAsJsonAsync(value.Value, value.Value.GetType(), json.Value.SerializerOptions, context.RequestAborted)
                    .ConfigureAwait(false);
                break;
            case AddonStatusResult status:
                context.Response.StatusCode = status.StatusCode;
                break;
            case AddonProblemResult problem:
                await ApiProblem.WriteAddonAsync(context, problem.StatusCode, addonId + "." + problem.Code, ReasonPhrases.GetReasonPhrase(problem.StatusCode),
                    problem.Detail).ConfigureAwait(false);
                break;
            case AddonStoreLimitResult:
                await ApiProblem.Create(StatusCodes.Status409Conflict, AddonStoreErrors.StoreLimit, "The addon's store limit is reached.",
                    text: ProblemText.Of("problems.addon.store_limit"), extensions: AddonErrors.Concerning(addonId)).ExecuteAsync(context).ConfigureAwait(false);
                break;
            case AddonImageResult image:
                await WriteImageAsync(context, addonId, image).ConfigureAwait(false);
                break;
            default:
                throw new InvalidOperationException($"Addon {addonId} returned an unknown result {result?.GetType().Name ?? "null"}.");
        }
    }

    private static async Task WriteImageAsync(HttpContext context, string addonId, AddonImageResult image)
    {
        await using var content = image.Content;
        var tag = ImageEtagFor(addonId, image.EtagInputs);
        context.Response.Headers.ETag = tag;
        context.Response.Headers.CacheControl = "private, no-cache";
        if (EntityTagHeaderValue.TryParseList([.. context.Request.Headers.IfNoneMatch.OfType<string>()], out var sent)
            && sent.Any(t => t.Tag.Equals(tag, StringComparison.Ordinal) || t.Tag.Equals("*", StringComparison.Ordinal)))
        {
            context.Response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = image.ContentType;
        await content.CopyToAsync(context.Response.Body, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>
    /// The ETag of an addon image (D157 (6)): a hash over the addon id and the inputs, each length-prefixed so no two
    /// input lists give the same text.
    /// </summary>
    public static string ImageEtagFor(string addonId, IReadOnlyList<string> inputs)
    {
        ArgumentNullException.ThrowIfNull(addonId);
        ArgumentNullException.ThrowIfNull(inputs);
        var text = new StringBuilder();
        foreach (var part in inputs.Prepend(addonId))
            text.Append(part.Length).Append(':').Append(part).Append('\n');
        return ImageEtag.Compute(Encoding.UTF8.GetBytes(text.ToString()));
    }

    private sealed class HttpAddonRequest(HttpContext context, Guid userId, bool isAdmin, IServiceProvider services, JsonSerializerOptions options)
        : AddonRequest
    {
        public override IReadOnlyDictionary<string, string> RouteValues { get; } = context.Request.RouteValues
            .Where(v => v.Value is not null)
            .ToDictionary(v => v.Key, v => Convert.ToString(v.Value, System.Globalization.CultureInfo.InvariantCulture)!, StringComparer.OrdinalIgnoreCase);

        public override Guid UserId => userId;

        public override bool IsAdmin => isAdmin;

        public override Snugshelf.Addons.Abstractions.Items.AddonViewer Viewer => new(userId, isAdmin);

        public override string Language { get; } = RequestLanguage.From(context.Request);

        public override IServiceProvider Services => services;

        public override CancellationToken RequestAborted => context.RequestAborted;

        public override IReadOnlyList<string> GetQueryValues(string name) =>
            context.Request.Query.TryGetValue(name, out var values) ? [.. values.OfType<string>()] : [];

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
