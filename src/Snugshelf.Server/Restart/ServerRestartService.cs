using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Security;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Restart;

/// <summary>Body of <c>POST /admin/restart</c>: the caller's password confirms the restart.</summary>
public sealed record RestartRequest(string? Password);

/// <summary>
/// Result of a restart request: accepted, or the problem with status, code, English <see cref="Title"/>, server text (D173)
/// and, when throttled, the wait.
/// </summary>
public sealed record RestartOutcome(bool Accepted, int Status = StatusCodes.Status202Accepted, string? Code = null, string? Title = null,
    TimeSpan? RetryAfter = null, ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    string? IProblemOutcome.Message => Title;

    public static RestartOutcome Fail(int status, string code, string title) => new(false, status, code, title);

    public static RestartOutcome Fail(int status, string code, string title, ProblemText text, IReadOnlyList<ProblemField>? fields = null) =>
        new(false, status, code, title, Text: text, Fields: fields);
}

/// <summary>The server restart of ADDONS.md 10 (work package scope item 8).</summary>
public interface IServerRestart
{
    /// <summary>Checks the request and writes the audit entry; an accepted request is followed by <see cref="Stop"/>.</summary>
    Task<RestartOutcome> RequestAsync(Guid actorId, string? password, IPAddress? address, CancellationToken cancellationToken);

    /// <summary>The ordered stop with exit code 0; the container's restart policy starts the server again.</summary>
    void Stop();
}

/// <summary>
/// Checks in this order: password present (400), <c>Server:AllowRestart</c> (409 <c>feature.unavailable</c>), the
/// caller still an active admin (401) and the password (throttled per user and address, 403), no running
/// <c>backup</c> job (409 <c>server.busy</c>). Then audit <c>ServerRestarted</c>. A backup that starts after the check
/// is interrupted by the ordered stop like at any other shutdown.
/// </summary>
public sealed class ServerRestartService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    SnugshelfSettings settings,
    IPasswordHasher hasher,
    IFailedAttemptThrottle throttle,
    IHostApplicationLifetime lifetime,
    ProcessExitCode exitCode,
    TimeProvider time) : IServerRestart
{
    public async Task<RestartOutcome> RequestAsync(Guid actorId, string? password, IPAddress? address, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(password) || password.Length > AccountRules.MaxPasswordLength)
            return RestartOutcome.Fail(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "The password is required.",
                ProblemText.Of("problems.request.invalid.restart_password_required"));
        if (!settings.Server.AllowRestart)
            return RestartOutcome.Fail(StatusCodes.Status409Conflict, AddonErrors.FeatureUnavailable, "Restarting the server is switched off (Server:AllowRestart).",
                ProblemText.Of("problems.feature.unavailable.restart_switched_off"));

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await AdminConfirmation.ConfirmAsync(db, throttle, hasher, actorId, password, address, cancellationToken).ConfigureAwait(false) is { } refused)
            return new RestartOutcome(false, refused.Status, refused.Code, refused.Title, refused.RetryAfter, refused.Text, refused.Fields);

        if (await db.Jobs.AsNoTracking().AnyAsync(j => j.Kind == JobKinds.Backup && j.State == JobState.Running, cancellationToken).ConfigureAwait(false))
            return RestartOutcome.Fail(StatusCodes.Status409Conflict, AddonErrors.ServerBusy, "A backup is running; restart after it finished.",
                ProblemText.Of("problems.server.busy.restart_backup_running"));

        SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.ServerRestarted, new JsonObject { ["source"] = "api" },
            ActorId: actorId, Ip: address?.ToString()), time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new RestartOutcome(true);
    }

    public void Stop()
    {
        exitCode.Set(ExitCodes.Ok);
        lifetime.StopApplication();
    }
}
