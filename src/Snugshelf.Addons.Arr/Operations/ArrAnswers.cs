using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr;

/// <summary>The problems of the operations. The host has a text for every code, so a refusal names only code, variant and arguments.</summary>
internal static class ArrAnswers
{
    /// <summary>How often a change is tried when others keep changing the same instance: the API has no version for one.</summary>
    public const int InstanceTries = 3;

    public static AddonResult Problem(string code, int status, string? variant = null, IReadOnlyDictionary<string, object?>? arguments = null) =>
        AddonResult.Problem(code, status, variant, arguments);

    public static AddonResult Problem(string code, int status, string variant, string argument, object value) =>
        AddonResult.Problem(code, status, variant, new Dictionary<string, object?>(StringComparer.Ordinal) { [argument] = value });

    public static AddonResult NotFound() => Problem(ArrErrors.NotFound, 404);

    public static AddonResult TargetNotFound() => Problem(ArrErrors.TargetNotFound, 404);

    /// <summary>
    /// <paramref name="operation"/> with the refusals of <see cref="IAddonServices"/> as problems; <paramref name="notFound"/> is the
    /// answer for a row deleted meanwhile. A changed row starts it again until <paramref name="tries"/> are used.
    /// </summary>
    public static async Task<AddonResult> RunAsync(Func<Task<AddonResult>> operation, Func<AddonResult> notFound, int tries = 1)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await operation().ConfigureAwait(false);
            }
            catch (AddonServiceException e) when (e is { Code: AddonServiceCodes.Conflict, RefusedCode: null } && attempt < tries)
            {
            }
            catch (AddonServiceException e) when (Refusal(e, notFound) is { } answer)
            {
                return answer;
            }
        }
    }

    /// <summary><c>null</c> for a refusal the operations rule out before the call: a defect, not an answer.</summary>
    private static AddonResult? Refusal(AddonServiceException refused, Func<AddonResult> notFound) => (refused.Code, refused.RefusedCode) switch
    {
        (AddonServiceCodes.NotFound, _) => notFound(),
        (AddonServiceCodes.Busy, AddonServiceRefusals.ActionsPending) => refused.PendingActions is { } count
            ? Problem(ArrErrors.UnmonitorPending, 409, "count", "count", count)
            : Problem(ArrErrors.UnmonitorPending, 409),
        (AddonServiceCodes.Busy, { } code) => Problem(code, 409),
        (AddonServiceCodes.Invalid, AddonServiceRefusals.TargetNameTaken) => Problem(ArrErrors.TargetNameTaken, 400),
        (AddonServiceCodes.Conflict, AddonServiceRefusals.TargetDefaultConflict) => Problem(ArrErrors.TargetConflict, 409),
        (AddonServiceCodes.Conflict, _) => Problem(ArrErrors.VersionConflict, 409),
        _ => null,
    };
}
