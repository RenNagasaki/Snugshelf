using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Http;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Addons.Legacy;

/// <summary>Hands a call of an operation declared by <see cref="ILegacyEndpoints"/> to the addon that answers it.</summary>
public interface ILegacyDispatcher
{
    /// <summary>
    /// The answer of <paramref name="operationId"/>. <paramref name="body"/> is the JSON body the endpoint bound, which the
    /// handler reads through <c>ReadJsonAsync</c>; <c>null</c> without one.
    /// </summary>
    Task<IResult> DispatchAsync(HttpContext context, string operationId, object? body = null);
}

public sealed class LegacyDispatcher(
    LegacyOperations operations,
    AddonRegistry registry,
    AddonResultWriter answers,
    SettingsLoadResult settings,
    IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json) : ILegacyDispatcher
{
    public async Task<IResult> DispatchAsync(HttpContext context, string operationId, object? body = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(operationId);
        var (addonId, operation) = operations.Get(operationId);
        var callerId = SnugshelfClaims.UserId(context.User);
        if (callerId is null && context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is null)
            return ApiProblem.NotSignedIn();

        var addon = registry.IsSealed ? registry.Find(addonId) : null;
        if (addon is null || addon.Contributions.LegacyOperations.FirstOrDefault(o => o.OperationId == operationId) is not { } registration)
            return await UnavailableAsync(context, addonId, operation).ConfigureAwait(false);

        // The result is written after this method, so the scope lives as long as the response.
        var scope = addon.Services.CreateAsyncScope();
        context.Response.RegisterForDisposeAsync(scope);
        var request = new HttpLegacyRequest(context, callerId, scope.ServiceProvider, body, settings.Settings?.Http.BaseUrl, json.Value.SerializerOptions);
        return await answers.CallAsync(context, addon, $"operation {operationId}", legacy: true, () => registration.Handler(request)).ConfigureAwait(false);
    }

    private async Task<IResult> UnavailableAsync(HttpContext context, string addonId, LegacyOperation operation) =>
        operation.Unavailable is { } answer
            ? await answers.ToResultAsync(context, addonId, AddonTexts.Empty, legacy: true, answer(context)).ConfigureAwait(false)
            : ApiProblem.Create(StatusCodes.Status404NotFound, AddonErrors.NotFound, "The addon that answers this operation is not loaded.",
                text: ProblemText.Of("problems.addon.not_found"), extensions: AddonErrors.Concerning(addonId));
}
