using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Import.Runs;
using Snugshelf.Import.Sources;
using Snugshelf.Import.Registries;

namespace Snugshelf.Import.SelfImport;

/// <summary>
/// A type of <c>GET /self-import/types</c>: the stored <see cref="Type"/>, the addon that registers it and the WebUI label
/// key (<see cref="ReservedImportSources.LabelKey"/>).
/// </summary>
public sealed record SelfImportTypeView(string Type, string AddonId, string LabelKey);

/// <summary><c>POST /self-import/{type}/pins</c>: open the <see cref="AuthUrl"/>, then poll the PIN.</summary>
public sealed record SelfImportPinView(string PinId, string Code, Uri AuthUrl, DateTimeOffset ExpiresAt);

public enum SelfImportPinState
{
    Pending,
    SignedIn,
    Expired,
}

/// <summary>PIN check: <see cref="Session"/> (one-time id of the sign-in) once <see cref="SelfImportPinState.SignedIn"/>.</summary>
public sealed record SelfImportPinStatus(SelfImportPinState State, string? Session, string? AccountName);

/// <summary>
/// A server of the signed-in user. <see cref="Configured"/>: an import source of this server exists (playlists, watched
/// state and ratings possible), <see cref="ImportSourceId"/> is that source.
/// </summary>
public sealed record SelfImportServerView(string MachineIdentifier, string Name, bool Owned, bool Configured, Guid? ImportSourceId);

/// <summary>
/// <c>POST /self-import/{type}/jobs</c>: <see cref="Session"/> from the PIN check, the parts, and for anything but the
/// watchlist the <see cref="MachineIdentifier"/> of a configured server.
/// </summary>
public sealed record SelfImportStart(string? Session, IReadOnlyList<SelfImportPart>? Parts, string? MachineIdentifier);

/// <summary>The started job (answered as <c>202 { jobId }</c>).</summary>
public sealed record SelfImportStarted(Guid JobId);

/// <summary>A self-import job of the caller: state, error code and the counters (<c>self.*</c>).</summary>
public sealed record SelfImportJobView(Guid JobId, JobState State, string? ErrorCode, IReadOnlyDictionary<string, long> Result, DateTimeOffset CreatedAt, DateTimeOffset? FinishedAt);

/// <summary>Result of a self-import call: value or HTTP status with code.</summary>
public sealed record SelfImportResult<T>(T? Value, int Status = StatusCodes.Status200OK, string? Code = null, string? Message = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
    where T : class
{
    public static SelfImportResult<T> Fail(int status, string code, string message) => new(null, status, code, message);

    public static SelfImportResult<T> Fail(int status, string code, string message, ProblemText text) => new(null, status, code, message, text);
}

/// <summary>
/// Self-import of the signed-in user (D155 (h), (p)): PIN sign-in, the user's servers, starting the job, its state. The
/// token stays in <see cref="SelfImportSessions"/>; the job carries only a one-time id. Only servers that are a configured
/// import source take playlists, watched state and ratings (records hang on that source); the watchlist works always.
/// <c>{type}</c> is any available type with the self-import capability, built-in or <c>&lt;addonId&gt;:&lt;name&gt;</c>
/// (decision 5 of plan <c>m8-ext-import-feeds</c>).
/// </summary>
public sealed class SelfImportService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IImportSources sources,
    IImportSourceSnapshots snapshots,
    IImportSourceRegistry registry,
    SelfImportSessions sessions,
    IJobScheduler scheduler)
{
    /// <summary>The types available now with the self-import capability, in registry order; empty when there is none.</summary>
    public async Task<IReadOnlyList<SelfImportTypeView>> ListTypesAsync(CancellationToken cancellationToken)
    {
        var snapshot = await snapshots.TakeAsync(cancellationToken).ConfigureAwait(false);
        return
        [
            .. registry.Available(snapshot).Where(i => i.Has(ImportSourceCapabilities.SelfImport))
                .Select(i => new SelfImportTypeView(i.Type, i.AddonId, ReservedImportSources.LabelKey(i))),
        ];
    }

    public async Task<SelfImportResult<SelfImportPinView>> CreatePinAsync(Guid userId, string type, CancellationToken cancellationToken)
    {
        if (await SourceAsync(type, cancellationToken).ConfigureAwait(false) is not { } source)
            return UnknownType<SelfImportPinView>(type);
        try
        {
            var pin = await source.CreatePinAsync(cancellationToken).ConfigureAwait(false);
            sessions.AddPin(userId, type, pin.PinId, pin.ExpiresAt);
            return new(new SelfImportPinView(pin.PinId, pin.Code, pin.AuthUrl, pin.ExpiresAt));
        }
        catch (SourceUnavailableException e)
        {
            return Unavailable<SelfImportPinView>(e);
        }
    }

    /// <summary>Pending, signed in (token kept, one-time session id returned) or expired; a foreign PIN is 404.</summary>
    public async Task<SelfImportResult<SelfImportPinStatus>> CheckPinAsync(Guid userId, string type, string pinId, CancellationToken cancellationToken)
    {
        if (await SourceAsync(type, cancellationToken).ConfigureAwait(false) is not { } source)
            return UnknownType<SelfImportPinStatus>(type);
        if (!sessions.OwnsPin(userId, type, pinId))
            return SelfImportResult<SelfImportPinStatus>.Fail(StatusCodes.Status404NotFound, SelfImportErrors.SignInNotFound, "Unknown or expired sign-in.");
        try
        {
            var check = await source.CheckPinAsync(pinId, cancellationToken).ConfigureAwait(false);
            if (check.Token is { } token)
            {
                sessions.RemovePin(type, pinId);
                var identity = await source.GetIdentityAsync(token, cancellationToken).ConfigureAwait(false);
                return new(new SelfImportPinStatus(SelfImportPinState.SignedIn, sessions.AddToken(userId, type, token), identity.Name));
            }
            if (check.Expired)
            {
                sessions.RemovePin(type, pinId);
                return new(new SelfImportPinStatus(SelfImportPinState.Expired, null, null));
            }
            return new(new SelfImportPinStatus(SelfImportPinState.Pending, null, null));
        }
        catch (SourceUnavailableException e)
        {
            return Unavailable<SelfImportPinStatus>(e);
        }
    }

    public async Task<SelfImportResult<IReadOnlyList<SelfImportServerView>>> ServersAsync(Guid userId, string type, string session, CancellationToken cancellationToken)
    {
        if (await SourceAsync(type, cancellationToken).ConfigureAwait(false) is not { } source)
            return UnknownType<IReadOnlyList<SelfImportServerView>>(type);
        if (sessions.Peek(userId, type, session) is not { } token)
            return SignInExpired<IReadOnlyList<SelfImportServerView>>();
        try
        {
            var servers = await source.GetServersAsync(token, cancellationToken).ConfigureAwait(false);
            var configured = await ConfiguredAsync(type, cancellationToken).ConfigureAwait(false);
            return new(
            [
                .. servers.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.MachineIdentifier, StringComparer.Ordinal)
                    .Select(s => new SelfImportServerView(s.MachineIdentifier, s.Name, s.Owned, configured.ContainsKey(s.MachineIdentifier),
                        configured.TryGetValue(s.MachineIdentifier, out var id) ? id : null)),
            ]);
        }
        catch (SourceUnavailableException e)
        {
            return Unavailable<IReadOnlyList<SelfImportServerView>>(e);
        }
    }

    /// <summary>
    /// Starts the job: parts required; anything but the watchlist needs a configured server (400
    /// <see cref="SelfImportErrors.ServerNotConfigured"/>). A registered self-import type that is not available now, and a
    /// reserved type whose addon did not load at this start, is 409 <see cref="ImportErrors.SourceTypeUnavailable"/>
    /// (ADDONS.md 9.2). The token moves to a new one-time id, so a session starts one job.
    /// </summary>
    public async Task<SelfImportResult<SelfImportStarted>> StartAsync(Guid userId, string type, SelfImportStart request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await SourceAsync(type, cancellationToken).ConfigureAwait(false) is null)
        {
            return registry.Find(type)?.Has(ImportSourceCapabilities.SelfImport) ?? ReservedImportSources.IsReserved(type)
                ? SelfImportResult<SelfImportStarted>.Fail(StatusCodes.Status409Conflict, ImportErrors.SourceTypeUnavailable,
                    $"The self-import type '{type}' is not available now.")
                : UnknownType<SelfImportStarted>(type);
        }
        var parts = (request.Parts ?? []).Distinct().ToList();
        if (parts.Count == 0 || parts.Any(p => !Enum.IsDefined(p)))
            return SelfImportResult<SelfImportStarted>.Fail(StatusCodes.Status400BadRequest, ImportSourceService.BadRequestCode, "Choose at least one part.",
                ProblemText.Of("problems.request.invalid.import_self_parts"));
        if (string.IsNullOrEmpty(request.Session) || sessions.Peek(userId, type, request.Session) is null)
            return SignInExpired<SelfImportStarted>();
        Guid? sourceId = null;
        if (parts.Any(p => p != SelfImportPart.Watchlist))
        {
            var configured = await ConfiguredAsync(type, cancellationToken).ConfigureAwait(false);
            if (request.MachineIdentifier is not { } machine || !configured.TryGetValue(machine, out var id))
                return SelfImportResult<SelfImportStarted>.Fail(StatusCodes.Status400BadRequest, SelfImportErrors.ServerNotConfigured,
                    "Playlists, watched state and ratings need a server that is configured as an import source.");
            sourceId = id;
        }
        if (sessions.Move(userId, type, request.Session) is not { } tokenId)
            return SignInExpired<SelfImportStarted>();
        var parameters = new ImportRunJobParameters(DryRun: false, Watchlist: false,
            Self: new SelfImportJobParameters(userId, type, tokenId, parts, sourceId is null ? null : request.MachineIdentifier));
        var job = await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.ImportRun, sourceId is null ? null : JobTargetTypes.ImportSource, sourceId, parameters),
            cancellationToken).ConfigureAwait(false);
        return new(new SelfImportStarted(job.JobId));
    }

    /// <summary>A self-import job of the caller, 404 for any other job.</summary>
    public async Task<SelfImportResult<SelfImportJobView>> GetJobAsync(Guid userId, Guid jobId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var job = await db.Jobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId && j.Kind == JobKinds.ImportRun, cancellationToken).ConfigureAwait(false);
        if (job is null || ReadSelf(job.Parameters) is not { } self || self.UserId != userId)
            return SelfImportResult<SelfImportJobView>.Fail(StatusCodes.Status404NotFound, ProblemJobNotFound, "Unknown job.");
        var result = ReadResult(job.Result);
        return new(new SelfImportJobView(job.Id, job.State, job.Error, result, job.CreatedAt, job.FinishedAt));
    }

    /// <summary>Forgets a sign-in before it expires.</summary>
    public void Forget(Guid userId, string type, string session)
    {
        if (sessions.Peek(userId, type, session) is not null)
            sessions.Remove(session);
    }

    /// <summary>Code of an unknown job (like <c>jobs.not_found</c> of the job API).</summary>
    public const string ProblemJobNotFound = "jobs.not_found";

    /// <summary>The self-import capability of <paramref name="type"/> when the type is available now, else <c>null</c>.</summary>
    private async Task<ISelfImportSource?> SourceAsync(string type, CancellationToken cancellationToken)
    {
        var snapshot = await snapshots.TakeAsync(cancellationToken).ConfigureAwait(false);
        return sources.TryGet(type, snapshot, out var handle) ? handle.SelfImport : null;
    }

    private async Task<Dictionary<string, Guid>> ConfiguredAsync(string type, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await db.ImportSources.AsNoTracking().Where(s => s.Type == type && s.ArchivedAt == null && s.SourceInstanceKey != null)
            .Select(s => new { s.Id, s.SourceInstanceKey }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var result = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var row in rows.OrderBy(r => r.Id))
            result.TryAdd(row.SourceInstanceKey!, row.Id);
        return result;
    }

    private static SelfImportJobParameters? ReadSelf(string parameters)
    {
        try
        {
            return JsonSerializer.Deserialize<ImportRunJobParameters>(parameters, JobJson.Options)?.Self;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Dictionary<string, long> ReadResult(string? json)
    {
        if (string.IsNullOrEmpty(json))
            return [];
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, long>>(json, JobJson.Options) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static SelfImportResult<T> UnknownType<T>(string type)
        where T : class => SelfImportResult<T>.Fail(StatusCodes.Status404NotFound, ImportErrors.SourceTypeUnknown, $"No self-import for type '{type}'.");

    private static SelfImportResult<T> SignInExpired<T>()
        where T : class => SelfImportResult<T>.Fail(StatusCodes.Status400BadRequest, SelfImportErrors.SignInExpired, "The sign-in expired; sign in again.");

    private static SelfImportResult<T> Unavailable<T>(SourceUnavailableException e)
        where T : class => SelfImportResult<T>.Fail(e.Code == ImportErrors.SourceRateLimited ? StatusCodes.Status429TooManyRequests : StatusCodes.Status502BadGateway, e.Code, e.Message);
}
