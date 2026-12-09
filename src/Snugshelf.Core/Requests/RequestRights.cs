using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Requests;

/// <summary>
/// Who asks, with the effective role of the principal (D146): an API key of a DB admin is not an admin here (D138), it
/// gets the request rights of its row.
/// </summary>
public sealed record RequestPrincipal(
    Guid UserId,
    bool IsAdmin,
    bool IsGuest,
    bool Disabled,
    bool CanRequest,
    bool CanRequest4K,
    bool CanRequestAdvanced,
    bool AutoApprove,
    bool AutoApprove4K,
    RequestQuota? MovieQuota,
    RequestQuota? ShowQuota)
{
    public static RequestPrincipal Of(User user, bool effectiveAdmin)
    {
        ArgumentNullException.ThrowIfNull(user);
        return new RequestPrincipal(
            user.Id, effectiveAdmin, user.IsGuest, user.Disabled, user.CanRequest, user.CanRequest4K, user.CanRequestAdvanced,
            user.AutoApprove, user.AutoApprove4K,
            RequestQuota.Of(user.MovieQuotaLimit, user.MovieQuotaDays), RequestQuota.Of(user.ShowQuotaLimit, user.ShowQuotaDays));
    }
}

/// <summary>At most <see cref="Limit"/> units (movie requests or show seasons) within <see cref="Days"/> days.</summary>
public sealed record RequestQuota(int Limit, int Days)
{
    public const int MaxLimit = 1000;

    public const int MaxDays = 365;

    public static RequestQuota? Of(int? limit, int? days) => limit is { } l && days is { } d ? new RequestQuota(l, d) : null;

    public static bool IsValid(int limit, int days) => limit is >= 1 and <= MaxLimit && days is >= 1 and <= MaxDays;
}

/// <summary>An earlier request as the quota sees it.</summary>
public sealed record QuotaEntry(DiscoverKind Kind, DateTimeOffset CreatedAt, MediaRequestStatus Status, int Units);

/// <summary>Request rights and quotas (D146, REQUESTS "Rights and quotas"). Pure.</summary>
public static class RequestRights
{
    private static bool Active(RequestPrincipal p) => !p.IsGuest && !p.Disabled;

    public static bool MayRequest(RequestPrincipal principal, bool is4K)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (!Active(principal))
            return false;
        return principal.IsAdmin || (is4K ? principal.CanRequest4K : principal.CanRequest);
    }

    public static bool MayUseAdvanced(RequestPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return Active(principal) && (principal.IsAdmin || principal.CanRequestAdvanced);
    }

    public static bool AutoApproves(RequestPrincipal principal, bool is4K)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return Active(principal) && (principal.IsAdmin || (is4K ? principal.AutoApprove4K : principal.AutoApprove));
    }

    /// <summary>Statuses that use up quota: a declined or failed request does not.</summary>
    public static bool Counts(MediaRequestStatus status) =>
        status is MediaRequestStatus.Pending or MediaRequestStatus.Approved or MediaRequestStatus.Sent or MediaRequestStatus.Available;

    /// <summary>Units a request uses: one per movie, one per requested season of a show.</summary>
    public static int Units(DiscoverKind kind, IReadOnlyCollection<int>? seasons) =>
        kind == DiscoverKind.Movie ? 1 : Math.Max(1, seasons?.Count ?? 0);

    /// <summary>Remaining units of the kind's quota at <paramref name="now"/>, <c>null</c> = unlimited (admins, no quota).</summary>
    public static int? Remaining(RequestPrincipal principal, DiscoverKind kind, IEnumerable<QuotaEntry> history, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(history);
        if (principal.IsAdmin)
            return null;
        var quota = kind == DiscoverKind.Movie ? principal.MovieQuota : principal.ShowQuota;
        if (quota is null)
            return null;
        var since = now.AddDays(-quota.Days);
        var used = history.Where(h => h.Kind == kind && h.CreatedAt > since && Counts(h.Status)).Sum(h => h.Units);
        return Math.Max(0, quota.Limit - used);
    }
}
