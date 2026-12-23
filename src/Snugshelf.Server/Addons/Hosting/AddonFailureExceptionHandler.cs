using Microsoft.AspNetCore.Diagnostics;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Problems;
using Snugshelf.Data.Addons;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// An addon's code threw inside a synchronous core request (user deletion and every other request that reaches a store
/// callback): the core operation is rolled back already; the answer is 409 <c>addon.failed</c> with the addon id in
/// <c>addonId</c>, and notice <c>addon.failed</c> scoped to the addon. The purge jobs map the same failure themselves.
/// </summary>
// The pipeline builds exception handlers before the settings are checked, so the notices are resolved per failure.
public sealed partial class AddonFailureExceptionHandler(IServiceProvider services, ILogger<AddonFailureExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (exception is not AddonFailureException failure)
            return false;
        LogFailed(logger, failure.InnerException, failure.AddonId, httpContext.Request.Method, httpContext.Request.Path);
        await services.GetRequiredService<IAdminNotices>().RaiseAsync(AdminNoticeSeverity.Error, AddonErrors.Failed, failure.AddonId, AddonNoticeText.Truncate(failure.Message),
            CancellationToken.None).ConfigureAwait(false);
        await ApiProblem.Create(StatusCodes.Status409Conflict, AddonErrors.Failed, "An addon failed; nothing was changed.",
            text: ProblemText.Of("problems.addon.failed"), extensions: AddonErrors.Concerning(failure.AddonId)).ExecuteAsync(httpContext).ConfigureAwait(false);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Addon {AddonId} failed in {Method} {Path}; the operation was rolled back")]
    private static partial void LogFailed(ILogger logger, Exception? exception, string addonId, string method, PathString path);
}
