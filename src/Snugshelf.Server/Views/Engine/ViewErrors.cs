using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Views.Engine;

/// <summary>Problem answers of the view endpoints (VIEWS.md 3, 10) owned by the engine.</summary>
public static class ViewErrors
{
    /// <summary>An unknown or malformed route, or a resource the viewer may not see (never 403).</summary>
    public const string NotFound = "view.not_found";

    public static ProblemHttpResult NotFoundProblem() =>
        ApiProblem.Create(StatusCodes.Status404NotFound, NotFound, "The view does not exist.");
}
