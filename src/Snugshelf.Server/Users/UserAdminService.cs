using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Avatars;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Requests;
using Snugshelf.Core.Security;
using Snugshelf.Core.Users;
using Snugshelf.Data;
using Snugshelf.Data.Security;
using Snugshelf.Data.Users;
using Snugshelf.Metadata;
using Snugshelf.Metadata.Home;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Users;

/// <summary>
/// Ein User, wie ihn <c>/users</c> zeigt. Systemuser erscheinen nie. <see cref="MaxAge"/> leer = keine Grenze,
/// <see cref="UnratedPolicy"/> (<c>hide</c>, <c>show</c>) wirkt nur mit <see cref="MaxAge"/>, beides ohne Wirkung bei Admins (D66 Punkt 5).
/// Limits der Wiedergabe (D30, D39): leer oder 0 = unbegrenzt. <see cref="PlaybackPrefs"/> und <see cref="ThemeMusic"/>
/// (D125) nur bei <c>/users/me</c> (D81). <see cref="CanCreateChannels"/>: may create Live TV channels while
/// <c>liveTvCreators</c> is <c>adminsAndAllowed</c>. Request rights and quotas (D146): <c>null</c> quota = unlimited.
/// <see cref="SidebarOrder"/> (D150) like <see cref="PlaybackPrefs"/> only for <c>/users/me</c>, empty = default order.
/// <see cref="AmbientBackdrop"/> (D151) like <see cref="ThemeMusic"/> only for <c>/users/me</c>.
/// <see cref="HomeCarousel"/> (D152) only for <c>/users/me</c>, with the libraries the user sees right now.
/// <see cref="AvatarUrl"/> (D155): the signed avatar URL, <c>null</c> = initials.
/// <see cref="Language"/> and <see cref="EffectiveLanguage"/> (D162) only for <c>/users/me</c>: the stored user language
/// (<c>null</c> = server default) and the UI language that applies (<see cref="UiLanguages.Effective"/>).
/// <see cref="ThemeOwnLanguage"/> (D162) only for <c>/users/me</c>: prefer theme music in the user language.
/// </summary>
public sealed record UserView(
    Guid Id,
    string Name,
    string Role,
    bool IsGuest,
    bool Disabled,
    DateTimeOffset? DisabledAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastLoginAt,
    DateTimeOffset? LastActivityAt,
    int? MaxAge,
    string UnratedPolicy,
    int? MaxStreams = null,
    int? MaxTranscodes = null,
    long? MaxRemoteBitrate = null,
    PlaybackPrefs? PlaybackPrefs = null,
    int? MaxKeepMarks = null,
    bool? ThemeMusic = null,
    bool CanCreateChannels = false,
    bool CanRequest = false,
    bool CanRequest4K = false,
    bool CanRequestAdvanced = false,
    bool AutoApprove = false,
    bool AutoApprove4K = false,
    RequestQuota? MovieQuota = null,
    RequestQuota? ShowQuota = null,
    IReadOnlyList<string>? SidebarOrder = null,
    bool? AmbientBackdrop = null,
    HomeCarouselChoice? HomeCarousel = null,
    string? AvatarUrl = null,
    string? Language = null,
    string? EffectiveLanguage = null,
    bool? ThemeOwnLanguage = null)
{
    public static UserView From(User user, bool withPlaybackPrefs = false, HomeCarouselChoice? homeCarousel = null)
    {
        ArgumentNullException.ThrowIfNull(user);
        return new(user.Id, user.Name, AccessTokenService.RoleName(user.Role), user.IsGuest, user.Disabled, user.DisabledAt,
            user.CreatedAt, user.LastLoginAt, user.LastActivityAt, user.MaxAge, UserAdminService.PolicyName(user.UnratedPolicy),
            user.MaxStreams, user.MaxTranscodes, user.MaxRemoteBitrate,
            withPlaybackPrefs ? PlaybackJson.ReadPrefs(user.PlaybackPrefs) : null, user.MaxKeepMarks,
            withPlaybackPrefs ? !user.ThemeMusicMuted : null, user.CanCreateChannels,
            user.CanRequest, user.CanRequest4K, user.CanRequestAdvanced, user.AutoApprove, user.AutoApprove4K,
            RequestQuota.Of(user.MovieQuotaLimit, user.MovieQuotaDays), RequestQuota.Of(user.ShowQuotaLimit, user.ShowQuotaDays),
            withPlaybackPrefs ? SidebarOrderRules.Read(user.SidebarOrder) : null,
            withPlaybackPrefs ? !user.AmbientBackdropOff : null,
            homeCarousel,
            ThemeOwnLanguage: withPlaybackPrefs ? user.ThemeOwnLanguage : null);
    }
}

/// <summary>
/// The own home carousel choice (D152): <see cref="Mode"/> <c>newest</c> or <c>random</c>, <see cref="LibraryIds"/> the
/// libraries the random selection draws from, empty = the server default set.
/// </summary>
public sealed record HomeCarouselChoice(string Mode, IReadOnlyList<Guid> LibraryIds)
{
    /// <summary>The stored choice of <paramref name="user"/> without ids outside <paramref name="selectable"/>.</summary>
    public static HomeCarouselChoice Of(User user, IReadOnlyCollection<Guid> selectable)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(selectable);
        return new(user.HomeCarouselRandom ? HomeCarouselModes.Random : HomeCarouselModes.Newest, [.. user.HomeCarouselLibraryIds.Where(selectable.Contains)]);
    }
}

/// <summary>The own user language (D162): <see cref="Language"/> <c>de</c>, <c>en</c> or <c>null</c> = server default, and the UI language that applies.</summary>
public sealed record UserLanguageView(string? Language, string EffectiveLanguage);

/// <summary>The own theme option (D162): <see cref="OwnLanguage"/> = prefer theme music in the user language, off = original language first.</summary>
public sealed record ThemeLanguageView(bool OwnLanguage);

/// <summary>
/// Änderung durch einen Admin (<c>PATCH /users/{id}</c>), <c>null</c> = unverändert. <see cref="ClearMaxAge"/> entfernt die
/// Altersgrenze, zusammen mit <see cref="MaxAge"/> → 400 (D66 Punkt 5). Limits: 0 = unbegrenzt, negativ → 400 (D39, D81 M-7).
/// </summary>
public sealed record UserUpdate(
    UserRole? Role,
    int? MaxAge,
    bool ClearMaxAge,
    UnratedPolicy? UnratedPolicy,
    int? MaxStreams = null,
    int? MaxTranscodes = null,
    long? MaxRemoteBitrate = null,
    int? MaxKeepMarks = null,
    bool? CanCreateChannels = null,
    RequestRightsUpdate? Requests = null);

/// <summary>
/// Request rights and quotas of a <c>PATCH</c> (D146), <c>null</c> = unchanged. A quota object replaces the quota, the
/// clear flag removes it; both together, a limit outside 1..1000 or days outside 1..365 answer <c>user.quota_invalid</c>.
/// </summary>
public sealed record RequestRightsUpdate(
    bool? CanRequest = null,
    bool? CanRequest4K = null,
    bool? CanRequestAdvanced = null,
    bool? AutoApprove = null,
    bool? AutoApprove4K = null,
    RequestQuota? MovieQuota = null,
    bool ClearMovieQuota = false,
    RequestQuota? ShowQuota = null,
    bool ClearShowQuota = false)
{
    public bool GrantsAnyRight => CanRequest is true || CanRequest4K is true || CanRequestAdvanced is true || AutoApprove is true || AutoApprove4K is true;

    public bool QuotasValid => Valid(MovieQuota, ClearMovieQuota) && Valid(ShowQuota, ClearShowQuota);

    private static bool Valid(RequestQuota? quota, bool clear) =>
        quota is null || (!clear && RequestQuota.IsValid(quota.Limit, quota.Days));
}

/// <summary>Neue Einladung. <see cref="Code"/> steht nur in dieser Antwort, in der DB liegt nur der Hash (D42).</summary>
public sealed record InvitationCreated(Guid Id, string Code, DateTimeOffset ExpiresAt, string Role, bool IsGuest);

/// <summary>
/// Preset of an invitation (D155 (o)): the prefilled name, an optional picture (processed like a user avatar) and the
/// import account the redemption maps to the new user.
/// </summary>
public sealed record InvitationPreset(string? Name, byte[]? Picture, Guid? ImportSourceId, string? SourceAccountKey);

/// <summary>Neuer Reset-Code. <see cref="Code"/> steht nur in dieser Antwort (D42).</summary>
public sealed record ResetCodeCreated(Guid UserId, string Code, DateTimeOffset ExpiresAt);

/// <summary>
/// Ergebnis einer Admin-Aktion: Wert oder Fehler mit Status und Code. <see cref="Title"/> is the English <c>title</c>,
/// <see cref="Text"/> and <see cref="Fields"/> the server text and the failing form fields (D173).
/// </summary>
public sealed record UserResult<T>(T? Value, int Status = StatusCodes.Status200OK, string? Code = null, string? Title = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    string? IProblemOutcome.Message => Title;

    public static UserResult<T> Ok(T value) => new(value);

    public static UserResult<T> Fail(int status, string code, string title) => new(default, status, code, title);

    public static UserResult<T> Fail(int status, string code, string title, ProblemText text, IReadOnlyList<ProblemField>? fields = null) =>
        new(default, status, code, title, text, fields);

    /// <summary>A 400 <c>request.invalid</c> with the failing fields; the first field's text is the <c>detail</c>.</summary>
    public static UserResult<T> Invalid(string title, IReadOnlyList<ProblemField> fields) =>
        new(default, StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, title, fields[0].Text, fields);

    /// <summary>The refusal of a settings validator: its code, English message, text and field.</summary>
    public static UserResult<T> Refused(SettingsError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new(default, StatusCodes.Status400BadRequest, error.Code, error.Message, error.Text, error.Field is { } field ? [field] : null);
    }
}

/// <summary>
/// User-Verwaltung der Admins (ARCHITECTURE §7 „User-Lebenszyklus“, M0 T11): Einladung, Reset-Code, Sperren,
/// Entsperren, Rollenwechsel und Löschen. Alles, was die Menge der aktiven Admins ändern kann, läuft unter dem Lock
/// <see cref="SetupService.AdminSetLock"/>, gezählt wird in derselben Transaktion wie die Änderung (D38).
/// Generation und Sperre ändert nur <see cref="AuthRevocation"/>. Systemuser sind für alle Aktionen 404.
/// </summary>
public sealed class UserAdminService(
    IServiceProvider services,
    SnugshelfSettings settings,
    AuthRevocation revocation,
    IEnumerable<IUserDeletionStep> deletionSteps,
    IJobLock locks,
    IItemVisibilityCache visibility,
    ISessionRegistry sessions,
    IEventBus events,
    IUserAvatarUrls avatars,
    IAvatarStore avatarStore,
    IItemKinds kinds,
    TimeProvider time)
{
    private static readonly string[] NoLibraries = [];

    private const string MaxAgeInvalid = "maxAge must be one of 0, 6, 12, 16, 18.";

    private static ProblemText MaxAgeText => ProblemText.Of("problems.request.invalid.users_max_age", ("allowed", string.Join(", ", AgeRatingStages.All)));

    public async Task<IReadOnlyList<UserView>> ListAsync(CancellationToken cancellationToken)
    {
        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        var users = await db.Users.AsNoTracking().Where(u => !u.IsSystem).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. users.OrderBy(u => u.NameKey, StringComparer.Ordinal).Select(u => View(u))];
    }

    public async Task<UserView?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id && !u.IsSystem, cancellationToken).ConfigureAwait(false);
        return user is null ? null : View(user);
    }

    /// <summary>
    /// Einladung mit Ablauf <c>Auth:InviteDays</c>. Der Code steht nur in der Antwort. A <paramref name="preset"/> stores the
    /// prefilled name, the picture as <c>invite-&lt;id&gt;-&lt;sha8&gt;</c> (an unusable picture is left out) and the import account.
    /// </summary>
    public async Task<UserResult<InvitationCreated>> InviteAsync(
        Guid actorId, UserRole role, bool isGuest, int? maxAge, IReadOnlyList<Guid>? libraryIds, string? ip, CancellationToken cancellationToken,
        InvitationPreset? preset = null)
    {
        if (maxAge is { } age && !AgeRatingStages.IsValid(age))
            return UserResult<InvitationCreated>.Fail(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, MaxAgeInvalid, MaxAgeText);
        var now = time.GetUtcNow();
        var code = AccessCodes.Generate();
        var invitation = new Invitation
        {
            CodeHash = AccessCodes.Hash(AccessCodes.Normalize(code)!),
            CreatedAt = now,
            ExpiresAt = now.AddDays(settings.Auth.InviteDays),
            CreatedBy = actorId,
            Role = role,
            IsGuest = isGuest,
            MaxAge = maxAge,
            LibraryIds = JsonSerializer.Serialize(libraryIds?.Distinct().Select(i => i.ToString()) ?? NoLibraries),
        };
        if (preset is not null)
        {
            var name = preset.Name?.Trim();
            invitation.PresetName = string.IsNullOrEmpty(name) ? null : name.Length <= User.MaxNameLength ? name : name[..User.MaxNameLength];
            invitation.ImportSourceId = preset.SourceAccountKey is null ? null : preset.ImportSourceId;
            invitation.SourceAccountKey = preset.ImportSourceId is null ? null : preset.SourceAccountKey;
            if (preset.Picture is { Length: > 0 } picture)
            {
                using var stream = new MemoryStream(picture, writable: false);
                var saved = await avatarStore.SaveAsync(new AvatarTarget(AvatarTargetKind.InvitationPreset, invitation.Id), stream, null, cancellationToken).ConfigureAwait(false);
                invitation.PresetAvatarFile = saved.FileName;
            }
        }
        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        db.Invitations.Add(invitation);
        var audit = new JsonObject { ["invitationId"] = invitation.Id.ToString(), ["role"] = AccessTokenService.RoleName(role) };
        if (invitation.ImportSourceId is { } sourceId)
            audit["importSourceId"] = sourceId.ToString();
        SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.InviteCreated, audit, ActorId: actorId, Ip: ip), now);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            avatarStore.Delete(invitation.PresetAvatarFile);
            throw;
        }
        return UserResult<InvitationCreated>.Ok(new InvitationCreated(invitation.Id, code, invitation.ExpiresAt, AccessTokenService.RoleName(role), isGuest));
    }

    /// <summary>Reset-Code mit Ablauf <c>Auth:ResetHours</c>. Ältere Codes des Users werden ungültig.</summary>
    public async Task<UserResult<ResetCodeCreated>> CreateResetCodeAsync(Guid actorId, Guid userId, string? ip, CancellationToken cancellationToken)
    {
        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await FindUserAsync(db, userId, cancellationToken).ConfigureAwait(false);
        if (user is null)
            return UserResult<ResetCodeCreated>.Fail(StatusCodes.Status404NotFound, ProblemCodes.UserNotFound, "User not found.");
        var now = time.GetUtcNow();
        var (code, row) = await ResetCodes.IssueAsync(db, user.Id, now, TimeSpan.FromHours(settings.Auth.ResetHours), cancellationToken).ConfigureAwait(false);
        SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.ResetCodeCreated,
            new JsonObject { ["codeId"] = row.Id.ToString() }, user.Id, actorId, ip), now);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return UserResult<ResetCodeCreated>.Ok(new ResetCodeCreated(user.Id, code, row.ExpiresAt));
    }

    public Task<UserResult<UserView>> DisableAsync(Guid actorId, Guid userId, string? ip, CancellationToken cancellationToken) =>
        ChangeAdminSetAsync(actorId, userId, removesAdmin: true, selfForbidden: true, async (db, user) =>
            user.Disabled
                ? null
                : await revocation.DisableUserAsync(db, user, new SecurityAuditEntry(SecurityAuditKind.UserDisabled, [], user.Id, actorId, ip), cancellationToken)
                    .ConfigureAwait(false),
            cancellationToken);

    public Task<UserResult<UserView>> EnableAsync(Guid actorId, Guid userId, string? ip, CancellationToken cancellationToken) =>
        ChangeAdminSetAsync(actorId, userId, removesAdmin: false, selfForbidden: false, (db, user) =>
            Task.FromResult(!user.Disabled
                ? null
                : revocation.EnableUser(db, user, new SecurityAuditEntry(SecurityAuditKind.UserEnabled, [], user.Id, actorId, ip))),
            cancellationToken);

    /// <summary>Rollenwechsel. Herabstufen des letzten aktiven Admins → 409 <c>user.last_admin</c>.</summary>
    public Task<UserResult<UserView>> ChangeRoleAsync(Guid actorId, Guid userId, UserRole role, string? ip, CancellationToken cancellationToken) =>
        UpdateAsync(actorId, userId, new UserUpdate(role, null, false, null), ip, cancellationToken);

    /// <summary>
    /// <c>PATCH /users/{id}</c>: Rolle (wie <see cref="ChangeRoleAsync"/>) und Altersfreigabe in einer Transaktion. Eine
    /// geänderte Altersfreigabe schreibt <c>UserRestrictionsChanged</c> mit altem und neuem Wert in derselben Transaktion,
    /// nach dem Commit verwirft der Sichtbarkeits-Cache die Sicht des Users. Bei Admins gespeichert, ohne Wirkung.
    /// </summary>
    public Task<UserResult<UserView>> UpdateAsync(Guid actorId, Guid userId, UserUpdate update, string? ip, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (update.MaxAge is not null && update.ClearMaxAge)
            return Task.FromResult(UserResult<UserView>.Fail(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "Send either maxAge or clearMaxAge.",
                ProblemText.Of("problems.request.invalid.users_max_age_and_clear")));
        if (update.MaxAge is { } age && !AgeRatingStages.IsValid(age))
            return Task.FromResult(UserResult<UserView>.Fail(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, MaxAgeInvalid, MaxAgeText));
        if (update.MaxStreams is < 0 || update.MaxTranscodes is < 0 || update.MaxRemoteBitrate is < 0 || update.MaxKeepMarks is < 0)
            return Task.FromResult(UserResult<UserView>.Fail(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest,
                "maxStreams, maxTranscodes, maxRemoteBitrate and maxKeepMarks must be 0 (unlimited) or greater.",
                ProblemText.Of("problems.request.invalid.users_limits_negative")));
        if (update.Requests is { QuotasValid: false })
            return Task.FromResult(UserResult<UserView>.Fail(StatusCodes.Status400BadRequest, RequestErrors.QuotaInvalid,
                "A quota needs limit 1..1000 and days 1..365, and not together with its clear flag.",
                ProblemText.Of("problems.user.quota_invalid.users_ranges", ("maxLimit", RequestQuota.MaxLimit), ("maxDays", RequestQuota.MaxDays))));
        return ChangeAdminSetAsync(actorId, userId, removesAdmin: update.Role is { } target && target != UserRole.Admin, selfForbidden: false, async (db, user) =>
        {
            Action? committed = null;
            if (update.Role is { } role && user.Role != role)
            {
                user.AccessChangedAt = time.GetUtcNow();
                committed += (await revocation.ChangeRoleAsync(db, user, role, new SecurityAuditEntry(SecurityAuditKind.RoleChanged,
                    new JsonObject { ["from"] = AccessTokenService.RoleName(user.Role), ["to"] = AccessTokenService.RoleName(role) },
                    user.Id, actorId, ip), cancellationToken).ConfigureAwait(false)).Committed;
            }
            if (ApplyRestrictions(db, user, update, actorId, ip))
            {
                var (streams, transcodes) = (user.MaxStreams, user.MaxTranscodes);
                committed += () =>
                {
                    visibility.InvalidateUser(user.Id);
                    sessions.ApplyUserLimits(user.Id, streams, transcodes);
                };
            }
            return committed;
        }, cancellationToken, user => user.IsGuest && update.Requests is { GrantsAnyRight: true }
            ? UserResult<UserView>.Fail(StatusCodes.Status400BadRequest, RequestErrors.GuestNoRequests, "A guest cannot be given request rights.")
            : null);
    }

    private bool ApplyRestrictions(SnugshelfDbContext db, User user, UserUpdate update, Guid actorId, string? ip)
    {
        var maxAge = update.ClearMaxAge ? null : update.MaxAge ?? user.MaxAge;
        var unrated = update.UnratedPolicy ?? user.UnratedPolicy;
        var streams = update.MaxStreams ?? user.MaxStreams;
        var transcodes = update.MaxTranscodes ?? user.MaxTranscodes;
        var bitrate = update.MaxRemoteBitrate ?? user.MaxRemoteBitrate;
        var keeps = update.MaxKeepMarks ?? user.MaxKeepMarks;
        var channels = update.CanCreateChannels ?? user.CanCreateChannels;
        var detail = new JsonObject();
        if (maxAge != user.MaxAge)
            detail["maxAge"] = new JsonObject { ["from"] = user.MaxAge, ["to"] = maxAge };
        if (unrated != user.UnratedPolicy)
            detail["unratedPolicy"] = new JsonObject { ["from"] = PolicyName(user.UnratedPolicy), ["to"] = PolicyName(unrated) };
        // Limits der Wiedergabe sind Rechte des Users wie die Altersfreigabe (D81, M-7).
        if (streams != user.MaxStreams)
            detail["maxStreams"] = new JsonObject { ["from"] = user.MaxStreams, ["to"] = streams };
        if (transcodes != user.MaxTranscodes)
            detail["maxTranscodes"] = new JsonObject { ["from"] = user.MaxTranscodes, ["to"] = transcodes };
        if (bitrate != user.MaxRemoteBitrate)
            detail["maxRemoteBitrate"] = new JsonObject { ["from"] = user.MaxRemoteBitrate, ["to"] = bitrate };
        // Kontingent der Behalten-Markierungen (DELETION_RULES §Ausnahmen, M4): 0 wie leer = unbegrenzt (D39).
        if (keeps != user.MaxKeepMarks)
            detail["maxKeepMarks"] = new JsonObject { ["from"] = user.MaxKeepMarks, ["to"] = keeps };
        if (channels != user.CanCreateChannels)
            detail["canCreateChannels"] = new JsonObject { ["from"] = user.CanCreateChannels, ["to"] = channels };
        var applyRequests = RequestRightsChanges(user, update.Requests, detail);
        if (detail.Count == 0)
            return false;
        // Visibility inputs: delta sync clients must walk again (D157 (4)).
        if (maxAge != user.MaxAge || unrated != user.UnratedPolicy)
            user.AccessChangedAt = time.GetUtcNow();
        user.MaxAge = maxAge;
        user.UnratedPolicy = unrated;
        user.MaxStreams = streams;
        user.MaxTranscodes = transcodes;
        user.MaxRemoteBitrate = bitrate;
        user.MaxKeepMarks = keeps;
        user.CanCreateChannels = channels;
        applyRequests();
        SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.UserRestrictionsChanged, detail, user.Id, actorId, ip), time.GetUtcNow());
        return true;
    }

    /// <summary>Adds the changed request rights and quotas to <paramref name="detail"/>; the returned action writes them.</summary>
    private static Action RequestRightsChanges(User user, RequestRightsUpdate? update, JsonObject detail)
    {
        if (update is null)
            return () => { };
        var canRequest = update.CanRequest ?? user.CanRequest;
        var canRequest4K = update.CanRequest4K ?? user.CanRequest4K;
        var advanced = update.CanRequestAdvanced ?? user.CanRequestAdvanced;
        var autoApprove = update.AutoApprove ?? user.AutoApprove;
        var autoApprove4K = update.AutoApprove4K ?? user.AutoApprove4K;
        var oldMovie = RequestQuota.Of(user.MovieQuotaLimit, user.MovieQuotaDays);
        var oldShow = RequestQuota.Of(user.ShowQuotaLimit, user.ShowQuotaDays);
        var movie = update.ClearMovieQuota ? null : update.MovieQuota ?? oldMovie;
        var show = update.ClearShowQuota ? null : update.ShowQuota ?? oldShow;
        Flag("canRequest", user.CanRequest, canRequest);
        Flag("canRequest4K", user.CanRequest4K, canRequest4K);
        Flag("canRequestAdvanced", user.CanRequestAdvanced, advanced);
        Flag("autoApprove", user.AutoApprove, autoApprove);
        Flag("autoApprove4K", user.AutoApprove4K, autoApprove4K);
        if (movie != oldMovie)
            detail["movieQuota"] = new JsonObject { ["from"] = QuotaJson(oldMovie), ["to"] = QuotaJson(movie) };
        if (show != oldShow)
            detail["showQuota"] = new JsonObject { ["from"] = QuotaJson(oldShow), ["to"] = QuotaJson(show) };
        return () =>
        {
            user.CanRequest = canRequest;
            user.CanRequest4K = canRequest4K;
            user.CanRequestAdvanced = advanced;
            user.AutoApprove = autoApprove;
            user.AutoApprove4K = autoApprove4K;
            (user.MovieQuotaLimit, user.MovieQuotaDays) = (movie?.Limit, movie?.Days);
            (user.ShowQuotaLimit, user.ShowQuotaDays) = (show?.Limit, show?.Days);
        };

        void Flag(string name, bool from, bool to)
        {
            if (from != to)
                detail[name] = new JsonObject { ["from"] = from, ["to"] = to };
        }
    }

    private static JsonObject? QuotaJson(RequestQuota? quota) =>
        quota is null ? null : new JsonObject { ["limit"] = quota.Limit, ["days"] = quota.Days };

    /// <summary>
    /// <c>GET /users/me</c>: der eigene User samt <see cref="UserView.PlaybackPrefs"/>. <paramref name="viewer"/> (built like
    /// <c>GET /home</c>) limits <see cref="UserView.HomeCarousel"/> to the libraries visible right now.
    /// </summary>
    public async Task<UserView?> GetOwnAsync(Guid userId, ItemViewer viewer, CancellationToken cancellationToken)
    {
        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId && !u.IsSystem, cancellationToken).ConfigureAwait(false);
        return user is null ? null : await OwnViewAsync(db, user, viewer, cancellationToken).ConfigureAwait(false);
    }

    private async Task<UserView> OwnViewAsync(SnugshelfDbContext db, User user, ItemViewer viewer, CancellationToken cancellationToken)
    {
        var selectable = await RecentlyAddedHub.VisibleLibrariesAsync(db, kinds, viewer, cancellationToken).ConfigureAwait(false);
        var language = await LanguageViewAsync(db, user.Locale, cancellationToken).ConfigureAwait(false);
        return View(user, withPlaybackPrefs: true, HomeCarouselChoice.Of(user, selectable))
            with { Language = language.Language, EffectiveLanguage = language.EffectiveLanguage };
    }

    private static async Task<UserLanguageView> LanguageViewAsync(SnugshelfDbContext db, string? stored, CancellationToken cancellationToken)
    {
        var server = await LibrarySettingKeys.ServerLanguageAsync(db, cancellationToken).ConfigureAwait(false);
        return new UserLanguageView(UiLanguages.IsSupported(stored) ? stored : null, UiLanguages.Effective(stored, server));
    }

    /// <summary>
    /// <c>PUT /users/me</c> (D81, Review M-4): Präferenzen der Wiedergabe ersetzen. Sprachen werden auf ISO 639-2/B
    /// normalisiert, ein unbekannter Wert → 400 <c>request.invalid</c>. <paramref name="themeMusic"/> (D125) <c>null</c> = unverändert.
    /// <paramref name="ambientBackdrop"/> (D151): <c>null</c> = unchanged.
    /// </summary>
    public async Task<UserResult<UserView>> UpdateOwnPrefsAsync(Guid userId, ItemViewer viewer, PlaybackPrefs? prefs, bool? themeMusic, bool? ambientBackdrop,
        CancellationToken cancellationToken)
    {
        var (normalized, error) = (prefs ?? PlaybackPrefs.Empty).Normalize();
        if (normalized is null)
            return UserResult<UserView>.Invalid(error!, PrefsFields(prefs ?? PlaybackPrefs.Empty));
        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId && !u.IsSystem && !u.Disabled, cancellationToken).ConfigureAwait(false);
        if (user is null)
            return UserResult<UserView>.Fail(StatusCodes.Status401Unauthorized, ProblemCodes.TokenRevoked, "The sign-in is no longer valid.");
        user.PlaybackPrefs = PlaybackJson.Serialize(normalized);
        if (themeMusic is { } on)
            user.ThemeMusicMuted = !on;
        if (ambientBackdrop is { } ambient)
            user.AmbientBackdropOff = !ambient;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return UserResult<UserView>.Ok(await OwnViewAsync(db, user, viewer, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// <c>PUT /users/me/sidebar-order</c> (D150): replace the own sidebar order, <c>[]</c> = default order. Invalid keys
    /// -> 400 <c>request.invalid</c>. After the commit the event <c>sidebar-order</c> carries the stored order.
    /// </summary>
    public async Task<UserResult<IReadOnlyList<string>>> SetOwnSidebarOrderAsync(Guid userId, IReadOnlyList<string?>? order, CancellationToken cancellationToken)
    {
        if (SidebarOrderRules.Validate(order) is { } error)
            return UserResult<IReadOnlyList<string>>.Refused(error);
        IReadOnlyList<string> keys = [.. order!.Select(k => k!)];
        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId && !u.IsSystem && !u.Disabled, cancellationToken).ConfigureAwait(false);
        if (user is null)
            return UserResult<IReadOnlyList<string>>.Fail(StatusCodes.Status401Unauthorized, ProblemCodes.TokenRevoked, "The sign-in is no longer valid.");
        user.SidebarOrder = SidebarOrderRules.Serialize(keys);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        events.Publish(new SidebarOrderChangedEvent(userId, keys));
        return UserResult<IReadOnlyList<string>>.Ok(keys);
    }

    /// <summary><c>GET /users/me/home-shelves</c>: the own home shelves, <c>null</c> for an unknown user.</summary>
    public async Task<HomeShelvesView?> GetOwnHomeShelvesAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId && !u.IsSystem, cancellationToken).ConfigureAwait(false);
        return user is null ? null : HomeShelfRules.Resolve(user);
    }

    /// <summary>
    /// <c>PUT /users/me/home-shelves</c>: replace the own home shelves with <paramref name="shelves"/> in their order.
    /// Invalid entries -> 400 <c>request.invalid</c> (<see cref="HomeShelfRules.Validate"/>). After the commit the event
    /// <c>home-shelves</c> carries the resolved list.
    /// </summary>
    public async Task<UserResult<HomeShelvesView>> SetOwnHomeShelvesAsync(Guid userId, IReadOnlyList<HomeShelfInput?>? shelves, CancellationToken cancellationToken)
    {
        if (HomeShelfRules.Validate(shelves) is { } error)
            return UserResult<HomeShelvesView>.Refused(error);
        IReadOnlyList<HomeShelf> list = [.. shelves!.Select(s => new HomeShelf(s!.Key!, s.On!.Value))];
        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId && !u.IsSystem && !u.Disabled, cancellationToken).ConfigureAwait(false);
        if (user is null)
            return UserResult<HomeShelvesView>.Fail(StatusCodes.Status401Unauthorized, ProblemCodes.TokenRevoked, "The sign-in is no longer valid.");
        user.Sections = HomeShelfRules.Serialize(list);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var view = HomeShelfRules.Resolve(list);
        events.Publish(new HomeShelvesChangedEvent(userId, view.Shelves));
        return UserResult<HomeShelvesView>.Ok(view);
    }

    /// <summary>
    /// <c>PUT /users/me/home-carousel</c> (D152): replace the own carousel choice. <paramref name="mode"/> must be
    /// <c>newest</c> or <c>random</c>, <paramref name="libraryIds"/> <c>null</c> = <c>[]</c>, duplicates count once, at most
    /// <see cref="User.MaxHomeCarouselLibraries"/>, each a library <paramref name="viewer"/> may pick
    /// (<see cref="RecentlyAddedHub.VisibleLibrariesAsync"/>); otherwise 400 <c>request.invalid</c>. After the commit the
    /// event <c>home-carousel</c> carries the stored choice.
    /// </summary>
    public async Task<UserResult<HomeCarouselChoice>> SetOwnHomeCarouselAsync(Guid userId, ItemViewer viewer, string? mode, IReadOnlyList<Guid>? libraryIds,
        CancellationToken cancellationToken)
    {
        var refused = new List<(string Title, ProblemField Field)>();
        if (!HomeCarouselModes.IsValid(mode))
            refused.Add(($"mode must be '{HomeCarouselModes.Newest}' or '{HomeCarouselModes.Random}'.",
                new ProblemField("mode", ProblemText.Of("problems.request.invalid.users_carousel_mode"))));
        List<Guid> ids = [.. (libraryIds ?? []).Distinct()];
        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        if (ids.Count > User.MaxHomeCarouselLibraries)
        {
            refused.Add(($"libraryIds holds at most {User.MaxHomeCarouselLibraries} libraries.",
                new ProblemField("libraryIds", ProblemText.Of("problems.request.invalid.users_carousel_library_count", ("max", User.MaxHomeCarouselLibraries)))));
        }
        else
        {
            var selectable = await RecentlyAddedHub.VisibleLibrariesAsync(db, kinds, viewer, cancellationToken).ConfigureAwait(false);
            if (ids.FindIndex(id => !selectable.Contains(id)) is var unknown and >= 0)
                refused.Add(($"Unknown library {ids[unknown]}.", new ProblemField("libraryIds", ProblemText.Of("problems.request.invalid.users_carousel_library_unknown"))));
        }
        if (refused.Count > 0)
            return UserResult<HomeCarouselChoice>.Invalid(refused[0].Title, [.. refused.Select(r => r.Field)]);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId && !u.IsSystem && !u.Disabled, cancellationToken).ConfigureAwait(false);
        if (user is null)
            return UserResult<HomeCarouselChoice>.Fail(StatusCodes.Status401Unauthorized, ProblemCodes.TokenRevoked, "The sign-in is no longer valid.");
        user.HomeCarouselRandom = mode == HomeCarouselModes.Random;
        user.HomeCarouselLibraryIds = ids;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var choice = new HomeCarouselChoice(mode!, ids);
        events.Publish(new HomeCarouselChangedEvent(userId, choice.Mode, choice.LibraryIds));
        return UserResult<HomeCarouselChoice>.Ok(choice);
    }

    /// <summary>
    /// <c>PUT /users/me/language</c> (D162): store the own user language, <paramref name="language"/> one of
    /// <see cref="UiLanguages.Supported"/> or <c>null</c> = server default; anything else -> 400 <c>request.invalid</c>. After
    /// the commit the event <c>user-language</c> carries the stored and the effective language.
    /// </summary>
    public async Task<UserResult<UserLanguageView>> SetOwnLanguageAsync(Guid userId, string? language, CancellationToken cancellationToken)
    {
        if (language is not null && !UiLanguages.IsSupported(language))
            return UserResult<UserLanguageView>.Invalid($"language must be one of {string.Join(", ", UiLanguages.Supported)} or null.",
                [new ProblemField("language", ProblemText.Of("problems.request.invalid.users_language"))]);
        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId && !u.IsSystem && !u.Disabled, cancellationToken).ConfigureAwait(false);
        if (user is null)
            return UserResult<UserLanguageView>.Fail(StatusCodes.Status401Unauthorized, ProblemCodes.TokenRevoked, "The sign-in is no longer valid.");
        user.Locale = language;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var view = await LanguageViewAsync(db, language, cancellationToken).ConfigureAwait(false);
        events.Publish(new UserLanguageChangedEvent(userId, view.Language, view.EffectiveLanguage));
        return UserResult<UserLanguageView>.Ok(view);
    }

    /// <summary>
    /// <c>PUT /users/me/theme-language</c> (D162): store the own theme option. After the commit the event
    /// <c>theme-language</c> tells the user's other clients to refetch item views (their <c>themeUrl</c> changes).
    /// </summary>
    public async Task<UserResult<ThemeLanguageView>> SetOwnThemeLanguageAsync(Guid userId, bool ownLanguage, CancellationToken cancellationToken)
    {
        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId && !u.IsSystem && !u.Disabled, cancellationToken).ConfigureAwait(false);
        if (user is null)
            return UserResult<ThemeLanguageView>.Fail(StatusCodes.Status401Unauthorized, ProblemCodes.TokenRevoked, "The sign-in is no longer valid.");
        user.ThemeOwnLanguage = ownLanguage;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        events.Publish(new ThemeLanguageChangedEvent(userId, ownLanguage));
        return UserResult<ThemeLanguageView>.Ok(new ThemeLanguageView(ownLanguage));
    }

    /// <summary>Every playback preference <see cref="PlaybackPrefs.Normalize"/> refuses, keyed by its body path of <c>PUT /users/me</c>.</summary>
    private static List<ProblemField> PrefsFields(PlaybackPrefs prefs)
    {
        var fields = new List<ProblemField>();
        if (!string.IsNullOrWhiteSpace(prefs.AudioLang) && PlaybackLanguages.Normalize(prefs.AudioLang) is null)
            fields.Add(new("playbackPrefs.audioLang", ProblemText.Of("problems.request.invalid.users_audio_language")));
        if (prefs.SubtitleMode is { } mode && !Enum.IsDefined(mode))
            fields.Add(new("playbackPrefs.subtitleMode", ProblemText.Of("problems.request.invalid.users_subtitle_mode")));
        if (!string.IsNullOrWhiteSpace(prefs.SubtitleLang) && PlaybackLanguages.Normalize(prefs.SubtitleLang) is null)
            fields.Add(new("playbackPrefs.subtitleLang", ProblemText.Of("problems.request.invalid.users_subtitle_language")));
        if (prefs.MaxQuality is not null && !MaxQualities.IsValid(prefs.MaxQuality))
            fields.Add(new("playbackPrefs.maxQuality", ProblemText.Of("problems.request.invalid.users_max_quality")));
        if (fields.Count == 0)
            fields.Add(new("playbackPrefs", ProblemText.Of("problems.request.invalid.users_playback_prefs")));
        return fields;
    }

    /// <summary>Wie in der API (camelCase).</summary>
    public static string PolicyName(UnratedPolicy policy) => policy == UnratedPolicy.Show ? "show" : "hide";

    /// <summary>
    /// Löscht den User nach der Löschtabelle (ARCHITECTURE §7, D37): alle <see cref="IUserDeletionStep"/>s, dann der
    /// User selbst und ein Audit <c>UserDeleted</c> mit dem Pseudonym, alles in einer Transaktion. Ohne Historie in M0
    /// wirkt <paramref name="purgeHistory"/> erst mit den Wiedergabe-Tabellen (M3).
    /// </summary>
    public async Task<UserResult<bool>> DeleteAsync(Guid actorId, Guid userId, bool purgeHistory, string? ip, CancellationToken cancellationToken)
    {
        var result = await ChangeAdminSetAsync(actorId, userId, removesAdmin: true, selfForbidden: true, async (db, user) =>
        {
            var now = time.GetUtcNow();
            var context = new UserDeletionContext(user.Id, actorId, purgeHistory, services.GetRequiredService<IPseudonymizer>(), now);
            foreach (var step in deletionSteps.OrderBy(s => s.Order))
                await step.ApplyAsync(db, context, cancellationToken).ConfigureAwait(false);
            SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.UserDeleted,
                new JsonObject
                {
                    ["subject"] = context.Pseudonymizer.Pseudonymize(PseudonymPurpose.Audit, user.Id),
                    ["purgeHistory"] = purgeHistory,
                },
                ActorId: actorId, Ip: ip), now);
            db.Users.Remove(user);
            var change = revocation.UserDeleted(db, user.Id);
            return (Action?)(() =>
            {
                change.Committed();
                foreach (var afterCommit in context.AfterCommit)
                    afterCommit.Committed();
                events.Publish(new UserDeleted(user.Id));
            });
        }, cancellationToken).ConfigureAwait(false);
        return result.Code is null ? UserResult<bool>.Ok(true) : new UserResult<bool>(false, result.Status, result.Code, result.Title, result.Text, result.Fields);
    }

    private Task<UserResult<UserView>> ChangeAdminSetAsync(Guid actorId, Guid userId, bool removesAdmin, bool selfForbidden,
        Func<SnugshelfDbContext, User, Task<AuthChange?>> apply, CancellationToken cancellationToken) =>
        ChangeAdminSetAsync(actorId, userId, removesAdmin, selfForbidden, async (db, user) => Committed(await apply(db, user).ConfigureAwait(false)), cancellationToken);

    private static Action? Committed(AuthChange? change) => change is null ? null : change.Committed;

    /// <summary>
    /// Gemeinsamer Ablauf: Lock <c>admin-set</c>, Handelnden und Ziel frisch lesen, D38 prüfen, Änderung, Commit,
    /// danach die Folgen im Speicher (<see cref="AuthChange.Committed"/>, Sichtbarkeits-Cache). <paramref name="apply"/>
    /// gibt <c>null</c> zurück, wenn nichts zu tun ist.
    /// </summary>
    private async Task<UserResult<UserView>> ChangeAdminSetAsync(Guid actorId, Guid userId, bool removesAdmin, bool selfForbidden,
        Func<SnugshelfDbContext, User, Task<Action?>> apply, CancellationToken cancellationToken, Func<User, UserResult<UserView>?>? validate = null)
    {
        await using var adminSet = await locks.AcquireAsync(SetupService.AdminSetLock, cancellationToken).ConfigureAwait(false);
        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        // Der Handelnde kann gerade selbst gesperrt oder herabgestuft worden sein (parallele Sperren).
        var actor = await db.Users.SingleOrDefaultAsync(u => u.Id == actorId, cancellationToken).ConfigureAwait(false);
        if (actor is not { Role: UserRole.Admin, Disabled: false, IsSystem: false })
            return UserResult<UserView>.Fail(StatusCodes.Status401Unauthorized, ProblemCodes.TokenRevoked, "The signed-in admin is no longer an active admin.");
        var user = await FindUserAsync(db, userId, cancellationToken).ConfigureAwait(false);
        if (user is null)
            return UserResult<UserView>.Fail(StatusCodes.Status404NotFound, ProblemCodes.UserNotFound, "User not found.");
        if (selfForbidden && user.Id == actorId)
            return UserResult<UserView>.Fail(StatusCodes.Status409Conflict, ProblemCodes.SelfLockout, "You cannot disable or delete your own account.");
        if (removesAdmin && IsActiveAdmin(user)
            && await db.Users.CountAsync(u => u.Role == UserRole.Admin && !u.Disabled && !u.IsSystem, cancellationToken).ConfigureAwait(false) <= 1)
            return UserResult<UserView>.Fail(StatusCodes.Status409Conflict, ProblemCodes.LastAdmin, "This is the last active admin.");
        if (validate?.Invoke(user) is { } refused)
            return refused;

        // Eine Transaktion: Schritte (Löschtabelle, IGenerationRaisedStep) schreiben teils per ExecuteUpdate vor SaveChanges.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var committed = await apply(db, user).ConfigureAwait(false);
        if (committed is not null)
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            committed();
        }
        return UserResult<UserView>.Ok(View(user));
    }

    private UserView View(User user, bool withPlaybackPrefs = false, HomeCarouselChoice? homeCarousel = null) =>
        UserView.From(user, withPlaybackPrefs, homeCarousel) with { AvatarUrl = avatars.For(user.Id, user.AvatarFile) };

    private static bool IsActiveAdmin(User user) => user is { Role: UserRole.Admin, Disabled: false, IsSystem: false };

    private static Task<User?> FindUserAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken) =>
        db.Users.SingleOrDefaultAsync(u => u.Id == userId && !u.IsSystem, cancellationToken);

    private Task<SnugshelfDbContext> CreateContextAsync(CancellationToken cancellationToken) =>
        services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(cancellationToken);
}

/// <summary>Reset-Codes anlegen, gemeinsam für Admin-API und CLI <c>admin reset-password</c> (D38, D42).</summary>
public static class ResetCodes
{
    /// <summary>Feste Gültigkeit beim Notzugang über das CLI (§7).</summary>
    public static readonly TimeSpan CliLifetime = TimeSpan.FromHours(1);

    /// <summary>
    /// Legt einen neuen Code im Kontext an (noch ohne Speichern) und entfernt die noch nicht eingelösten älteren Codes
    /// des Users: Ein neuer Code macht ältere ungültig.
    /// </summary>
    public static async Task<(string Code, PasswordResetCode Row)> IssueAsync(
        SnugshelfDbContext db, Guid userId, DateTimeOffset now, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var older = await db.PasswordResetCodes.Where(c => c.UserId == userId && c.UsedAt == null)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        db.PasswordResetCodes.RemoveRange(older);
        var code = AccessCodes.Generate();
        var row = new PasswordResetCode
        {
            UserId = userId,
            CodeHash = AccessCodes.Hash(AccessCodes.Normalize(code)!),
            CreatedAt = now,
            ExpiresAt = now + lifetime,
        };
        db.PasswordResetCodes.Add(row);
        return (code, row);
    }
}
