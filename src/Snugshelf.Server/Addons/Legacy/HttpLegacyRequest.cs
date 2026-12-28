using System.Text.Json;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Server.Addons.Http;
using Snugshelf.Server.Auth;

namespace Snugshelf.Server.Addons.Legacy;

/// <summary>The <see cref="AddonLegacyRequest"/> over an HTTP request whose JSON body the endpoint already bound to <paramref name="body"/>.</summary>
internal sealed class HttpLegacyRequest(HttpContext context, Guid? callerId, IServiceProvider services, object? body, string? baseUrl, JsonSerializerOptions options)
    : AddonLegacyRequest
{
    public override Guid? CallerId => callerId;

    public override bool IsAdmin { get; } = SnugshelfClaims.IsAdmin(context.User);

    public override string BasePath { get; } = ServerUrls.BasePath(context.Request, baseUrl);

    public override IReadOnlyDictionary<string, string> RouteValues { get; } = HttpRequestValues.Route(context.Request);

    public override string Language { get; } = RequestLanguage.From(context.Request);

    public override IServiceProvider Services => services;

    public override CancellationToken RequestAborted => context.RequestAborted;

    public override IReadOnlyList<string> GetQueryValues(string name) => HttpRequestValues.Query(context.Request, name);

    // The addon has its own type for the body, so the bound value crosses over as JSON.
    public override ValueTask<T?> ReadJsonAsync<T>() where T : default => ValueTask.FromResult(body switch
    {
        null or JsonElement { ValueKind: JsonValueKind.Undefined or JsonValueKind.Null } => default,
        T value => value,
        _ => JsonSerializer.SerializeToElement(body, body.GetType(), options).Deserialize<T>(options),
    });

    protected override string BuildAbsoluteUrl(string path) => ServerUrls.Absolute(context.Request, baseUrl, path);
}
