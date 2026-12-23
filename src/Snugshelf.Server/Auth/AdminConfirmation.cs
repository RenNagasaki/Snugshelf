using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Auth;

/// <summary>Why an admin action confirmed by the admin's password was refused.</summary>
public sealed record AdminConfirmationFailure(int Status, string Code, string Title, TimeSpan? RetryAfter = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    string? IProblemOutcome.Message => Title;
}

/// <summary>
/// Confirms a sensitive admin action: the actor is read fresh (it may just have been disabled or demoted) and must be an
/// active admin, then the password is checked through the failed attempt throttle.
/// </summary>
public static class AdminConfirmation
{
    public static async Task<AdminConfirmationFailure?> ConfirmAsync(SnugshelfDbContext db, IFailedAttemptThrottle throttle,
        IPasswordHasher hasher, Guid actorId, string password, IPAddress? address, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var actor = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == actorId, cancellationToken).ConfigureAwait(false);
        if (actor is not { Role: UserRole.Admin, Disabled: false, IsSystem: false })
            return new(StatusCodes.Status401Unauthorized, ProblemCodes.TokenRevoked, "The signed-in admin is no longer an active admin.",
                Text: ProblemText.Of("problems.auth.token_revoked.not_admin"));
        var check = throttle.VerifyPassword(hasher, actor, password, address);
        if (check.RetryAfter is { } wait)
            return new(StatusCodes.Status429TooManyRequests, ProblemCodes.TooManyAttempts, ThrottledProblem.Title, wait, ThrottledProblem.Text(wait));
        return check.Valid ? null : new(StatusCodes.Status403Forbidden, ProblemCodes.InvalidCredentials, "The password is wrong.",
            Text: ProblemText.Of("problems.auth.invalid_credentials.confirmation"));
    }
}
