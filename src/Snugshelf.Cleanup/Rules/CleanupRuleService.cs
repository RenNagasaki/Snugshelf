using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Cleanup.Actions;
using Snugshelf.Cleanup.Api;
using Snugshelf.Cleanup.Runs;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Scheduling;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;

namespace Snugshelf.Cleanup.Rules;

/// <summary>
/// Ergebnis von <see cref="CleanupRuleService"/>. Fehler: <see cref="Status"/> mit <see cref="Code"/>; ohne Code bei 400 ein
/// allgemeiner Eingabefehler (<c>request.invalid</c>), bei 409 ein Versionskonflikt (<c>item.conflict</c> setzt der Endpunkt
/// im Host, Review M-7). <see cref="Detail"/> is a JSON object the host copies into the problem's extensions (<c>path</c>,
/// <c>libraries</c>); <see cref="Text"/> is the server text of the site (D173).
/// </summary>
public sealed record CleanupRuleResult<T>(T? Value, int Status, string? Code = null, string? Message = null, string? Detail = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    public bool IsOk => Status is >= 200 and < 300;

    public static CleanupRuleResult<T> Ok(T value, int status = 200) => new(value, status);

    public static CleanupRuleResult<T> Fail(int status, string? code, string message, string? detail = null) => new(default, status, code, message, detail);

    public static CleanupRuleResult<T> Fail(int status, string? code, string message, ProblemText text, string? detail = null) =>
        new(default, status, code, message, detail, text);

    public CleanupRuleResult<TOther> As<TOther>() => new(default, Status, Code, Message, Detail, Text, Fields);
}

/// <summary>
/// Regeln schreiben (Plan <c>m4-rules</c>, DELETION_RULES §Regel-Aufbau, D19, D106 (8)): Anlegen immer im DryRun, Ändern
/// (scharf + Änderung außer <c>Name</c>/<c>Enabled</c>/<c>Schedule</c> → DryRun <c>cleanup.rule.changed</c> ohne Hinweis),
/// Löschen, <c>arm</c>/<c>disarm</c>, Lauf von Hand, Vorschau, Vorlagen. <c>PUT</c>/<c>DELETE</c>/<c>arm</c>/<c>disarm</c>
/// holen <c>cleanup-run</c> per <c>TryAcquire</c> (belegt → 409 <c>cleanup.run_in_progress</c>, kein Warten im Request).
/// Kandidaten-Übergänge nur über <see cref="ICleanupCandidates"/>, DryRun nur über <see cref="CleanupRuleTransitions"/>.
/// </summary>
public sealed class CleanupRuleService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IJobLock locks,
    IJobScheduler scheduler,
    ICleanupCandidates candidates,
    CleanupActionRegistry actions,
    CleanupMatcher matcher,
    CleanupQueries queries,
    IEventBus events,
    TimeProvider time,
    IItemKinds kinds,
    ManagerOwnership managers)
{
    /// <summary>Höchstzahl der Items einer Vorschau, darüber <c>Truncated</c>.</summary>
    public const int PreviewLimit = 200;

    public const int MaxGraceDays = 3650;
    public const int MaxActivePlaybackDays = 3650;

    public IReadOnlyList<CleanupRuleTemplate> Templates() => CleanupRuleTemplates.All;

    public async Task<CleanupRuleResult<CleanupRuleView>> CreateAsync(CleanupRuleInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var now = time.GetUtcNow();
        var rule = new CleanupRule { Name = "", NameKey = "", CreatedAt = now, ChangedAt = now };
        if (input.Name is null || input.Scope is null || input.Action is null || input.LibraryIds is null)
        {
            return Missing(input) is { } missing ? missing.As<CleanupRuleView>()
                : CleanupRuleResult<CleanupRuleView>.Fail(400, null, "Name, scope, action and libraryIds are required.",
                    ProblemText.Of("problems.request.invalid.cleanup_rule_required"));
        }
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var applied = await ApplyAsync(db, rule, input, isNew: true, cancellationToken).ConfigureAwait(false);
        if (applied.Error is { } error)
            return error.As<CleanupRuleView>();
        rule.DryRun = true;
        db.CleanupRules.Add(rule);
        AddLinks(db, rule.Id, applied.Libraries, applied.Users);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            if (await NameTakenAsync(rule, cancellationToken).ConfigureAwait(false))
                return NameTaken(rule.Name);
            throw;
        }
        return CleanupRuleResult<CleanupRuleView>.Ok((await queries.GetRuleAsync(rule.Id, cancellationToken).ConfigureAwait(false))!, 201);
    }

    public async Task<CleanupRuleResult<CleanupRuleView>> UpdateAsync(Guid id, CleanupRuleInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Version is null)
            return CleanupRuleResult<CleanupRuleView>.Fail(400, null, "version is required.", ProblemText.Of("problems.request.invalid.cleanup_rule_version"));
        return await UnderRunLockAsync(id, async (db, rule) =>
        {
            if (rule.Version != input.Version)
                return new Work(Conflict());
            var before = Matching(rule, await LibrariesOfAsync(db, id, cancellationToken).ConfigureAwait(false),
                await UsersOfAsync(db, id, cancellationToken).ConfigureAwait(false));
            var applied = await ApplyAsync(db, rule, input, isNew: false, cancellationToken).ConfigureAwait(false);
            if (applied.Error is { } error)
                return new Work(error);
            var now = time.GetUtcNow();
            rule.ChangedAt = now;
            await db.CleanupRuleLibraries.Where(l => l.RuleId == id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.CleanupRuleUsers.Where(u => u.RuleId == id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            AddLinks(db, id, applied.Libraries, applied.Users);
            CandidateChange? change = null;
            if (!rule.DryRun && before != Matching(rule, applied.Libraries, applied.Users))
            {
                change = await candidates.ReleaseForRuleAsync(db, id, now, cancellationToken).ConfigureAwait(false);
                await CleanupRuleTransitions.ToDryRunAsync(db, [id], CleanupDryRunReasons.Changed, notify: false, now, cancellationToken).ConfigureAwait(false);
            }
            return Work.Done(change);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CleanupRuleResult<bool>> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var held = await locks.TryAcquireAsync(JobLockKeys.CleanupRun, cancellationToken).ConfigureAwait(false);
        if (held is null)
            return CleanupRuleResult<bool>.Fail(409, CleanupErrors.RunInProgress, "A cleanup run is in progress.", RuleLockedText);
        await using (held.ConfigureAwait(false))
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            if (!await db.CleanupRules.AnyAsync(r => r.Id == id, cancellationToken).ConfigureAwait(false))
                return NotFound<bool>();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var changed = await CleanupRuleTransitions.DeleteRuleAsync(db, id, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            foreach (var candidate in changed)
            {
                events.Publish(new CleanupCandidateChanged(candidate.Id, candidate.ItemId, candidate.LibraryId, candidate.State,
                    CleanupCandidateStates.IsActive(candidate.State) ? candidate.DeleteAt : null));
            }
            return CleanupRuleResult<bool>.Ok(true, 204);
        }
    }

    /// <summary>
    /// Scharf schalten: gültige Bedingungen, Historien-Felder nur mit <c>HistoryBaselineAt</c> an jeder Bibliothek (D19),
    /// Prüfung der Aktion (<see cref="ICleanupAction.CheckArmAsync"/>, Code durchgereicht), feste Auswahl ohne gesperrte User.
    /// A <c>managerMonitored</c> condition needs every media manager row served and every library's content kind served
    /// (<see cref="ManagerServiceSet.Blocks"/>), else 409 <c>cleanup.rule.manager_unavailable</c>, whatever the action.
    /// </summary>
    public Task<CleanupRuleResult<CleanupRuleView>> ArmAsync(Guid id, CancellationToken cancellationToken) =>
        UnderRunLockAsync(id, async (db, rule) =>
        {
            var conditions = CleanupConditions.Parse(rule.Conditions);
            if (CheckConditions(conditions, rule.Scope) is { } invalid)
                return new Work(invalid);
            var libraryIds = await LibrariesOfAsync(db, id, cancellationToken).ConfigureAwait(false);
            var libraries = await db.Libraries.AsNoTracking().Where(l => libraryIds.Contains(l.Id) && l.DeletingAt == null).ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            if (libraries.Count == 0)
            {
                return new Work(CleanupRuleResult<CleanupRuleView>.Fail(409, CleanupErrors.RuleLibraryInvalid, "The rule has no library.",
                    ProblemText.Of("problems.cleanup.rule.library_invalid.none_left")));
            }
            if (CleanupConditions.Fields(conditions).Any(CleanupConditionFields.History.Contains))
            {
                var missing = libraries.Where(l => l.HistoryBaselineAt is null).OrderBy(l => l.Name, StringComparer.Ordinal).ToList();
                if (missing.Count > 0)
                {
                    return new Work(CleanupRuleResult<CleanupRuleView>.Fail(409, CleanupErrors.RuleHistoryBaselineMissing,
                        "History conditions need a history baseline in every library of the rule (import or confirmation).",
                        ProblemText.Of("problems.cleanup.rule.history_baseline_missing.libraries", ("count", missing.Count),
                            ("libraries", string.Join(", ", missing.Select(l => l.Name)))),
                        new JsonObject { ["libraries"] = new JsonArray([.. missing.Select(l => (JsonNode)JsonValue.Create(l.Id.ToString("D")))]) }.ToJsonString()));
                }
            }
            if (CleanupConditions.UsesField(conditions, CleanupConditionFields.ManagerMonitored)
                && (await managers.LoadServicesAsync(cancellationToken).ConfigureAwait(false)).Blocks(libraries.Select(l => managers.ContentKindOf(l.Type))))
            {
                return new Work(CleanupRuleResult<CleanupRuleView>.Fail(409, CleanupErrors.RuleManagerUnavailable,
                    "The rule asks whether a media manager monitors its titles, and a media manager it needs is not available.",
                    ProblemText.Of("problems.cleanup.rule.manager_unavailable.monitored_condition")));
            }
            var folders = await db.LibraryFolders.AsNoTracking().Where(f => libraryIds.Contains(f.LibraryId)).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (await actions.For(rule.Action).CheckArmAsync(new CleanupArmContext(rule, conditions, libraries, folders), cancellationToken).ConfigureAwait(false)
                is { } code)
            {
                return new Work(ArmRefused(code, rule.Action));
            }
            if (rule.UserSet == CleanupUserSet.Explicit && await (from link in db.CleanupRuleUsers
                                                                  join user in db.Users on link.UserId equals user.Id
                                                                  where link.RuleId == id && user.Disabled
                                                                  select link.UserId).AnyAsync(cancellationToken).ConfigureAwait(false))
            {
                return new Work(CleanupRuleResult<CleanupRuleView>.Fail(409, CleanupErrors.RuleUserInvalid, "A selected user is disabled.",
                    ProblemText.Of("problems.cleanup.rule.user_invalid.disabled")));
            }
            var now = time.GetUtcNow();
            rule.DryRun = false;
            rule.DryRunReason = null;
            rule.ArmedAt = now;
            rule.ChangedAt = now;
            return Work.Done();
        }, cancellationToken);

    /// <summary>Zurück in den DryRun, ohne Grund und ohne Admin-Hinweis (Review M-4); ihre <c>Pending</c>-Kandidaten verlieren die Regel.</summary>
    public Task<CleanupRuleResult<CleanupRuleView>> DisarmAsync(Guid id, CancellationToken cancellationToken) =>
        UnderRunLockAsync(id, async (db, rule) =>
        {
            var now = time.GetUtcNow();
            CandidateChange? change = null;
            if (!rule.DryRun)
            {
                change = await candidates.ReleaseForRuleAsync(db, id, now, cancellationToken).ConfigureAwait(false);
                await CleanupRuleTransitions.ToDryRunAsync(db, [id], reason: null, notify: false, now, cancellationToken).ConfigureAwait(false);
            }
            rule.DryRunReason = null;
            rule.ChangedAt = now;
            return Work.Done(change);
        }, cancellationToken);

    /// <summary>Lauf von Hand (auch im DryRun): <c>202 { jobId }</c>, angehaltener Lauf der Regel → 409 <c>cleanup.run_paused</c> (Review M-5).</summary>
    public async Task<CleanupRuleResult<JobEnqueueResult>> RunAsync(Guid id, CancellationToken cancellationToken)
    {
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await db.CleanupRules.AnyAsync(r => r.Id == id, cancellationToken).ConfigureAwait(false))
                return NotFound<JobEnqueueResult>();
            if (await db.CleanupRuns.AnyAsync(r => r.RuleId == id && r.State == CleanupRunState.Paused, cancellationToken).ConfigureAwait(false))
                return CleanupRuleResult<JobEnqueueResult>.Fail(409, CleanupErrors.RunPaused, "A paused run of this rule waits for approval or discard.");
        }
        var job = await scheduler.EnqueueAsync(CleanupRunJobParameters.ForRule(id, CleanupRunTrigger.Manual), cancellationToken).ConfigureAwait(false);
        return CleanupRuleResult<JobEnqueueResult>.Ok(job, 202);
    }

    /// <summary>
    /// Vorschau der gespeicherten Regel, mit <paramref name="draft"/> als Entwurf über ihr (nichts gespeichert). Treffer zuerst
    /// (nach Titel), dann Items, die nur eine Behalten-Markierung hält (<c>KeptBy</c> mit Usernamen, nie die Notiz), dann
    /// unbekannte (*arr nicht erreichbar, Platz nicht messbar: Grund als Code in <c>Reasons</c>). <c>Count</c>/<c>Bytes</c> nur Treffer.
    /// </summary>
    public async Task<CleanupRuleResult<CleanupPreview>> PreviewAsync(Guid id, CleanupRuleInput? draft, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var stored = await db.CleanupRules.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, cancellationToken).ConfigureAwait(false);
        if (stored is null)
            return NotFound<CleanupPreview>();
        IReadOnlyList<Guid> libraries = await LibrariesOfAsync(db, id, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<CleanupRuleUser> users = await UsersOfAsync(db, id, cancellationToken).ConfigureAwait(false);
        if (draft is not null)
        {
            var applied = await ApplyAsync(db, stored, draft, isNew: false, cancellationToken, checkName: false).ConfigureAwait(false);
            if (applied.Error is { } error)
                return error.As<CleanupPreview>();
            libraries = applied.Libraries;
            users = applied.Users;
        }
        var conditions = CleanupConditions.Parse(stored.Conditions);
        if (CleanupConditions.Validate(conditions) is not null)
            return CleanupRuleResult<CleanupPreview>.Ok(new CleanupPreview(0, 0, [], false));
        var evaluated = await matcher.EvaluateAsync(new CleanupRuleShape(stored, conditions, libraries, users), null,
            v => v.Matched || v.Unknown || (v.ConditionsMet && v.Held == CleanupHoldReasons.Keep), cancellationToken).ConfigureAwait(false);
        var matched = evaluated.Where(e => e.Verdict.Matched).ToList();
        var ordered = matched.OrderBy(e => e.Unit.Item.Title, StringComparer.CurrentCulture).ThenBy(e => e.Unit.Item.Id)
            .Concat(evaluated.Where(e => e.Verdict.Held == CleanupHoldReasons.Keep).OrderBy(e => e.Unit.Item.Title, StringComparer.CurrentCulture))
            .Concat(evaluated.Where(e => e.Verdict.Unknown).OrderBy(e => e.Unit.Item.Title, StringComparer.CurrentCulture))
            .ToList();
        var shown = ordered.Take(PreviewLimit).ToList();
        var userIds = shown.SelectMany(e => e.Verdict.WaitingFor.Concat(e.Verdict.Keep?.UserIds ?? [])).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken).ConfigureAwait(false);
        List<string> Names(IEnumerable<Guid> ids) => [.. ids.Select(i => names.GetValueOrDefault(i)).OfType<string>().Order(StringComparer.CurrentCulture)];
        var items = shown.Select(e => new CleanupPreviewItem(e.Unit.Item.Id, e.Unit.Version?.Id, e.Unit.Item.Title, e.Unit.Bytes, e.Verdict.Reasons,
            Names(e.Verdict.WaitingFor), e.Verdict.Held == CleanupHoldReasons.Keep ? Names(e.Verdict.Keep!.UserIds) : null)).ToList();
        return CleanupRuleResult<CleanupPreview>.Ok(new CleanupPreview(matched.Count, matched.Sum(m => m.Unit.Bytes), items, ordered.Count > PreviewLimit));
    }

    private sealed record Applied(List<Guid> Libraries, List<CleanupRuleUser> Users, CleanupRuleResult<CleanupRuleView>? Error = null);

    /// <summary>Prüft <paramref name="input"/> und überträgt die gesetzten Felder auf <paramref name="rule"/> (bei <c>isNew</c> mit Standardwerten).</summary>
    private async Task<Applied> ApplyAsync(SnugshelfDbContext db, CleanupRule rule, CleanupRuleInput input, bool isNew, CancellationToken cancellationToken,
        bool checkName = true)
    {
        static Applied Fail(string code, string message, ProblemText text, string? detail = null) =>
            new([], [], CleanupRuleResult<CleanupRuleView>.Fail(400, code, message, text, detail));

        if (input.Name is not null)
        {
            var name = input.Name.Trim();
            if (name.Length is 0 or > CleanupRule.MaxNameLength)
            {
                return Fail(CleanupErrors.RuleNameInvalid, $"The name needs 1 to {CleanupRule.MaxNameLength} characters.",
                    ProblemText.Of("problems.cleanup.rule.name_invalid.length", ("max", CleanupRule.MaxNameLength)));
            }
            var key = User.NormalizeName(name);
            if (checkName && await db.CleanupRules.AnyAsync(r => r.NameKey == key && r.Id != rule.Id, cancellationToken).ConfigureAwait(false))
                return new([], [], NameTaken(name));
            rule.Name = name;
            rule.NameKey = key;
        }
        var scope = input.Scope ?? rule.Scope;
        var action = input.Action ?? rule.Action;
        var conditions = input.Conditions ?? (isNew ? CleanupConditions.Empty : CleanupConditions.Parse(rule.Conditions));
        if (CheckConditions(conditions, scope) is { } invalid)
            return new([], [], invalid);
        var written = CleanupConditions.Write(conditions);
        if (written.Length > CleanupRule.MaxConditionsLength)
        {
            return Fail(CleanupErrors.RuleConditionInvalid, "The condition tree is too large.", ProblemText.Of("problems.cleanup.rule.condition_invalid.too_large"),
                Path(""));
        }
        if (action == CleanupAction.MoveToTrash && CleanupConditions.UsesField(conditions, CleanupConditionFields.DiskFreePercent))
            return Fail(CleanupErrors.RuleActionInvalid, "MoveToTrash frees no space, it cannot follow a diskFreePercent trigger.", TrashDiskTriggerText);
        var schedule = input.Schedule is null ? rule.Schedule : string.IsNullOrWhiteSpace(input.Schedule) ? null : input.Schedule.Trim();
        if (schedule is not null && (schedule.Length > CleanupRule.MaxScheduleLength || !CronPlan.TryParse(schedule, out _, out _)))
            return Fail(CleanupErrors.RuleScheduleInvalid, "The schedule is not a valid cron expression.", ProblemText.Of("problems.cleanup.rule.schedule_invalid"));
        if ((input.ClearMaxItemsPerRun == true && input.MaxItemsPerRun is not null) || (input.ClearMaxBytesPerRun == true && input.MaxBytesPerRun is not null))
            return Fail(CleanupErrors.RuleLimitsInvalid, "Set a limit or clear it, not both.", ProblemText.Of("problems.cleanup.rule.limits_invalid.set_or_clear"));
        var maxItems = input.ClearMaxItemsPerRun == true ? null : input.MaxItemsPerRun ?? rule.MaxItemsPerRun;
        var maxBytes = input.ClearMaxBytesPerRun == true ? null : input.MaxBytesPerRun ?? rule.MaxBytesPerRun;
        var grace = input.GraceDays ?? rule.GraceDays;
        var playback = input.ActivePlaybackDays ?? rule.ActivePlaybackDays;
        if (maxItems is < 1 || maxBytes is < 1 || grace is < 0 or > MaxGraceDays || playback is < 0 or > MaxActivePlaybackDays)
        {
            return Fail(CleanupErrors.RuleLimitsInvalid, "Limits must be at least 1, grace and active playback days between 0 and 3650.",
                ProblemText.Of("problems.cleanup.rule.limits_invalid.range", ("maxGraceDays", MaxGraceDays), ("maxPlaybackDays", MaxActivePlaybackDays)));
        }

        var libraries = input.LibraryIds?.ToList() ?? await LibrariesOfAsync(db, rule.Id, cancellationToken).ConfigureAwait(false);
        if (libraries.Count == 0 || libraries.Distinct().Count() != libraries.Count)
            return Fail(CleanupErrors.RuleLibraryInvalid, "Choose at least one library, each once.", ProblemText.Of("problems.cleanup.rule.library_invalid.each_once"));
        var types = await db.Libraries.AsNoTracking().Where(l => libraries.Contains(l.Id) && l.DeletingAt == null).Select(l => l.Type)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (types.Count != libraries.Count)
            return Fail(CleanupErrors.RuleLibraryInvalid, "A library does not exist or is being deleted.", ProblemText.Of("problems.cleanup.rule.library_invalid"));
        if (types.Any(t => !kinds.ForLibraryType(t).Any(d => d.Flags.HasFlag(ItemKindFlags.Listed))))
            return Fail(CleanupErrors.RuleLibraryInvalid, "Libraries without listed titles have no deletion rules.", ProblemText.Of("problems.cleanup.rule.library_invalid.no_rules"));
        Func<ItemKindDescriptor, bool>? wanted = scope switch
        {
            CleanupScope.Movie => d => d.Role == ItemKindRole.Standalone && d.Flags.HasFlag(ItemKindFlags.Listed),
            CleanupScope.Show or CleanupScope.Season or CleanupScope.Episode => d => d.Role == ItemKindRole.Series,
            _ => null,
        };
        if (wanted is not null && types.Any(t => !kinds.ForLibraryType(t).Any(wanted)))
        {
            var needs = scope == CleanupScope.Movie ? "standalone titles" : "series";
            return Fail(CleanupErrors.RuleScopeInvalid, $"Scope {scope} needs libraries with {needs}.", scope == CleanupScope.Movie
                ? ProblemText.Of("problems.cleanup.rule.scope_invalid.needs_standalone")
                : ProblemText.Of("problems.cleanup.rule.scope_invalid.needs_series"));
        }

        var userSet = input.UserSet ?? rule.UserSet;
        var ruleUsers = input.Users is { } given
            ? [.. given.Select(u => new CleanupRuleUser { RuleId = rule.Id, UserId = u.UserId, Mode = u.Mode })]
            : await UsersOfAsync(db, rule.Id, cancellationToken).ConfigureAwait(false);
        if (ruleUsers.Select(u => u.UserId).Distinct().Count() != ruleUsers.Count
            || (userSet == CleanupUserSet.Explicit && (ruleUsers.Count == 0 || ruleUsers.Any(u => u.Mode != CleanupRuleUserMode.Include))))
        {
            return Fail(CleanupErrors.RuleUserInvalid, "Each user once; a fixed selection needs at least one user and only include entries.",
                ProblemText.Of("problems.cleanup.rule.user_invalid.selection"));
        }
        var userIds = ruleUsers.Select(u => u.UserId).ToList();
        if (userIds.Count > 0 && await db.Users.CountAsync(u => userIds.Contains(u.Id) && !u.IsSystem, cancellationToken).ConfigureAwait(false) != userIds.Count)
            return Fail(CleanupErrors.RuleUserInvalid, "A user does not exist.", ProblemText.Of("problems.cleanup.rule.user_invalid.missing"));

        rule.Scope = scope;
        rule.Action = action;
        rule.Conditions = written;
        rule.Schedule = schedule;
        rule.MaxItemsPerRun = maxItems;
        rule.MaxBytesPerRun = maxBytes;
        rule.GraceDays = grace;
        rule.ActivePlaybackDays = playback;
        rule.UserSet = userSet;
        rule.Enabled = input.Enabled ?? rule.Enabled;
        rule.ExcludeGuests = input.ExcludeGuests ?? rule.ExcludeGuests;
        rule.ExcludeContinuing = input.ExcludeContinuing ?? rule.ExcludeContinuing;
        return new(libraries, ruleUsers);
    }

    /// <summary>
    /// <see cref="CleanupConditions.Validate"/> plus die Regeln des Baums (Review M-3): Ausschluss per <c>tag</c>/<c>collection</c>
    /// <c>notIn</c> und der Auslöser <c>diskFreePercent</c> nur auf der obersten <c>and</c>-Ebene (sonst umgeht ein
    /// <c>or</c>-Zweig sie), <c>hasNewerVersion</c> nur mit Scope <c>MediaVersion</c>. Fehler 400 mit Pfad im Detail.
    /// </summary>
    internal static CleanupRuleResult<CleanupRuleView>? CheckConditions(CleanupConditionNode conditions, CleanupScope scope)
    {
        if (CleanupConditions.Validate(conditions) is { } error)
            return CleanupRuleResult<CleanupRuleView>.Fail(400, CleanupErrors.RuleConditionInvalid, error.Message,
                error.Text ?? ProblemText.Of("problems.cleanup.rule.condition_invalid"), Path(error.Path));
        if (FindMisplaced(conditions, "", topLevel: conditions.Group is null || conditions.Group == CleanupConditionOps.And, depth: 0) is { } path)
        {
            return CleanupRuleResult<CleanupRuleView>.Fail(400, CleanupErrors.RuleConditionInvalid,
                "Exclusions (tag/collection notIn) and the diskFreePercent trigger belong on the top 'and' level.",
                ProblemText.Of("problems.cleanup.rule.condition_invalid.top_level_only"), Path(path));
        }
        if (FindOutOfScope(conditions, "", scope) is { } scopePath)
        {
            return CleanupRuleResult<CleanupRuleView>.Fail(400, CleanupErrors.RuleConditionInvalid, "This field does not fit the scope (hasNewerVersion needs MediaVersion).",
                ProblemText.Of("problems.cleanup.rule.condition_invalid.version_scope"), Path(scopePath));
        }
        return null;
    }

    private static string? FindMisplaced(CleanupConditionNode node, string path, bool topLevel, int depth)
    {
        if (node.Group is null)
        {
            var restricted = CleanupConditions.IsTopLevelOnly(node.Field, node.Op);
            return restricted && !(topLevel && depth <= 1) ? path : null;
        }
        var children = node.Children ?? [];
        for (var i = 0; i < children.Count; i++)
        {
            var childPath = path.Length == 0 ? $"children[{i}]" : $"{path}.children[{i}]";
            if (FindMisplaced(children[i], childPath, topLevel && depth == 0 && node.Group == CleanupConditionOps.And, depth + 1) is { } found)
                return found;
        }
        return null;
    }

    private static string? FindOutOfScope(CleanupConditionNode node, string path, CleanupScope scope)
    {
        if (!CleanupConditions.AllowedIn(node.Field, scope))
            return path;
        var children = node.Children ?? [];
        for (var i = 0; i < children.Count; i++)
        {
            if (FindOutOfScope(children[i], path.Length == 0 ? $"children[{i}]" : $"{path}.children[{i}]", scope) is { } found)
                return found;
        }
        return null;
    }

    private static string Path(string path) => new JsonObject { ["path"] = path }.ToJsonString();

    private static CleanupRuleResult<bool>? Missing(CleanupRuleInput input) =>
        input.Name is null ? CleanupRuleResult<bool>.Fail(400, CleanupErrors.RuleNameInvalid, "The name is required.", ProblemText.Of("problems.cleanup.rule.name_invalid.required"))
        : input.Scope is null ? CleanupRuleResult<bool>.Fail(400, CleanupErrors.RuleScopeInvalid, "The scope is required.", ProblemText.Of("problems.cleanup.rule.scope_invalid.required"))
        : input.Action is null ? CleanupRuleResult<bool>.Fail(400, CleanupErrors.RuleActionInvalid, "The action is required.", ProblemText.Of("problems.cleanup.rule.action_invalid.required"))
        : input.LibraryIds is null
            ? CleanupRuleResult<bool>.Fail(400, CleanupErrors.RuleLibraryInvalid, "Choose at least one library.", ProblemText.Of("problems.cleanup.rule.library_invalid.required"))
        : null;

    /// <summary>Was eine scharfe Regel bei Änderung in den DryRun schickt: alles außer Name, Enabled, Schedule (Review M-5).</summary>
    private static string Matching(CleanupRule rule, IReadOnlyList<Guid> libraries, IReadOnlyList<CleanupRuleUser> users) => string.Join('|',
        rule.Scope, rule.Action, CleanupConditions.Write(CleanupConditions.Parse(rule.Conditions)), rule.UserSet, rule.ExcludeGuests, rule.ActivePlaybackDays, rule.ExcludeContinuing, rule.GraceDays,
        rule.MaxItemsPerRun, rule.MaxBytesPerRun, string.Join(',', libraries.Order()),
        string.Join(',', users.OrderBy(u => u.UserId).Select(u => $"{u.UserId}:{u.Mode}")));

    private static void AddLinks(SnugshelfDbContext db, Guid ruleId, List<Guid> libraries, List<CleanupRuleUser> users)
    {
        db.CleanupRuleLibraries.AddRange(libraries.Select(l => new CleanupRuleLibrary { RuleId = ruleId, LibraryId = l }));
        db.CleanupRuleUsers.AddRange(users.Select(u => new CleanupRuleUser { RuleId = ruleId, UserId = u.UserId, Mode = u.Mode }));
    }

    private static Task<List<Guid>> LibrariesOfAsync(SnugshelfDbContext db, Guid ruleId, CancellationToken cancellationToken) =>
        db.CleanupRuleLibraries.AsNoTracking().Where(l => l.RuleId == ruleId).Select(l => l.LibraryId).ToListAsync(cancellationToken);

    private static Task<List<CleanupRuleUser>> UsersOfAsync(SnugshelfDbContext db, Guid ruleId, CancellationToken cancellationToken) =>
        db.CleanupRuleUsers.AsNoTracking().Where(u => u.RuleId == ruleId).ToListAsync(cancellationToken);

    private static CleanupRuleResult<T> NotFound<T>() => CleanupRuleResult<T>.Fail(404, CleanupErrors.RuleNotFound, "The rule does not exist.");

    private static readonly ProblemText RuleLockedText = ProblemText.Of("problems.cleanup.run_in_progress.rule_locked");

    private static readonly ProblemText TrashDiskTriggerText = ProblemText.Of("problems.cleanup.rule.action_invalid.trash_disk_trigger");

    /// <summary>The refusal of <see cref="ICleanupAction.CheckArmAsync"/>: one complete site key per action and code, else the code's default text.</summary>
    private static CleanupRuleResult<CleanupRuleView> ArmRefused(string code, CleanupAction action)
    {
        ProblemText? text = (code, action) switch
        {
            (CleanupErrors.MountMissing, CleanupAction.DeleteFiles) => ProblemText.Of("problems.cleanup.mount_missing.arm_delete_files"),
            (CleanupErrors.MountMissing, CleanupAction.MoveToTrash) => ProblemText.Of("problems.cleanup.mount_missing.arm_move_to_trash"),
            (CleanupErrors.RuleReadOnlyMount, CleanupAction.DeleteFiles) => ProblemText.Of("problems.cleanup.rule.read_only_mount.delete_files"),
            (CleanupErrors.RuleReadOnlyMount, CleanupAction.MoveToTrash) => ProblemText.Of("problems.cleanup.rule.read_only_mount.move_to_trash"),
            (CleanupErrors.RuleActionInvalid, CleanupAction.MoveToTrash) => TrashDiskTriggerText,
            (CleanupErrors.RuleManagerUnavailable, CleanupAction.DeleteViaManager) => ProblemText.Of("problems.cleanup.rule.manager_unavailable.delete_via_manager"),
            _ => null,
        };
        var message = $"The action {CleanupActions.StoredName(action)} cannot be armed for this rule.";
        return text is null ? CleanupRuleResult<CleanupRuleView>.Fail(409, code, message) : CleanupRuleResult<CleanupRuleView>.Fail(409, code, message, text);
    }

    private sealed record Work(CleanupRuleResult<CleanupRuleView>? Error, CandidateChange? Change = null)
    {
        public static Work Done(CandidateChange? change = null) => new(null, change);
    }

    /// <summary>
    /// Unter <c>cleanup-run</c> per <c>TryAcquire</c> (D106 (8)), in einer Transaktion, mit der getrackten Regel: speichert,
    /// committet, ruft danach <see cref="CandidateChange.Committed"/> (Client-Events) und liefert die Regel frisch gelesen.
    /// </summary>
    private async Task<CleanupRuleResult<CleanupRuleView>> UnderRunLockAsync(Guid id, Func<SnugshelfDbContext, CleanupRule, Task<Work>> work,
        CancellationToken cancellationToken)
    {
        var held = await locks.TryAcquireAsync(JobLockKeys.CleanupRun, cancellationToken).ConfigureAwait(false);
        if (held is null)
            return CleanupRuleResult<CleanupRuleView>.Fail(409, CleanupErrors.RunInProgress, "A cleanup run is in progress.", RuleLockedText);
        await using (held.ConfigureAwait(false))
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var rule = await db.CleanupRules.SingleOrDefaultAsync(r => r.Id == id, cancellationToken).ConfigureAwait(false);
            if (rule is null)
                return NotFound<CleanupRuleView>();
            var done = await work(db, rule).ConfigureAwait(false);
            if (done.Error is { } error)
                return error;
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict();
            }
            catch (DbUpdateException e) when (e is not DbUpdateConcurrencyException)
            {
                if (await NameTakenAsync(rule, cancellationToken).ConfigureAwait(false))
                    return NameTaken(rule.Name);
                throw;
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            done.Change?.Committed();
        }
        return CleanupRuleResult<CleanupRuleView>.Ok((await queries.GetRuleAsync(id, cancellationToken).ConfigureAwait(false))!);
    }

    /// <summary>Gleichzeitiges Anlegen oder Umbenennen auf denselben Namen: der Unique-Index auf <c>NameKey</c> entscheidet.</summary>
    private async Task<bool> NameTakenAsync(CleanupRule rule, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.CleanupRules.AnyAsync(r => r.NameKey == rule.NameKey && r.Id != rule.Id, cancellationToken).ConfigureAwait(false);
    }

    private static CleanupRuleResult<CleanupRuleView> NameTaken(string name) =>
        CleanupRuleResult<CleanupRuleView>.Fail(409, CleanupErrors.RuleNameTaken, "Another rule has this name.", ProblemText.Of("problems.cleanup.rule.name_taken.named", ("name", name)));

    private static CleanupRuleResult<CleanupRuleView> Conflict() =>
        CleanupRuleResult<CleanupRuleView>.Fail(409, null, "The rule was changed in the meantime.", ProblemText.Of("problems.item.conflict.cleanup_rule"));
}
