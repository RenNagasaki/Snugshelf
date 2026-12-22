using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Actions;
using Snugshelf.Cleanup.Api;
using Snugshelf.Cleanup.Candidates;
using Snugshelf.Cleanup.Rules;
using Snugshelf.Cleanup.Runs;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Data.Integrations;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Cleanup;

/// <summary>
/// Modul der Lösch-Regeln (M4 Welle 0b). Die Datenschicht (<c>Data/Cleanup</c>) registriert <c>AddSnugshelfItemPurge</c>.
/// Je Plan der Welle 1 eine eigene Modul-Methode, fest am Ende aufgerufen (wie M3 H-10); Pläne registrieren nur dort.
/// Spätere Registrierungen gewinnen (Handler je Job-Art, Aktion je <c>CleanupAction</c>, Matcher).
/// </summary>
public static class CleanupModule
{
    public static IServiceCollection AddSnugshelfCleanup(this IServiceCollection services)
    {
        services.AddSingleton<ICleanupMatcher, NoCleanupMatcher>();
        services.AddSingleton<ILibraryPathGuard, LibraryPathGuard>();
        services.AddSingleton<ILibraryVolumes, LibraryVolumes>();
        services.AddSingleton<CleanupScanRequests>();
        services.AddSingleton<CleanupActionRegistry>();
        services.AddSingleton<ICleanupAction, NotifyOnlyCleanupAction>();
        services.AddSingleton<ICleanupAction>(new UnavailableCleanupAction(CleanupAction.MoveToTrash));
        services.AddSingleton<ICleanupAction>(new UnavailableCleanupAction(CleanupAction.DeleteFiles));
        services.AddSingleton<ICleanupAction>(new UnavailableCleanupAction(CleanupAction.DeleteViaManager));
        services.AddSingleton<ICleanupUnmonitors, NoCleanupUnmonitors>();
        services.AddSingleton<CleanupStepLoop>();
        services.AddSingleton<IJobHandler, CleanupRunJobHandler>();
        services.AddSingleton<CleanupQueries>();
        services.AddSingleton<IModuleJobRecovery, CleanupRunRecovery>();
        services.AddSingleton<IStartupStep, CleanupStartupStep>();
        services.AddSingleton<IStartupStep, ArrOwnershipUpgradeStep>();
        services.AddSingleton<IStartupStep, LibraryTypeUnavailableStep>();
        services.AddSingleton<ManagerDependentRules>();
        services.AddExternalServiceChangeParticipant<ManagerChangeParticipant>();
        services.AddSingleton<IRestoreFollowUpStep, CleanupRestoreFollowUpStep>();

        services.AddSnugshelfCleanupRules();
        services.AddSnugshelfCleanupCandidates();
        services.AddSnugshelfCleanupActions();
        services.AddSnugshelfCleanupManagerDelete();
        services.AddManagerUnavailableStep();
        return services;
    }
}

/// <summary>Durchstich (Welle 0): keine Treffer. <c>m4-rules</c> registriert die echte Auswertung.</summary>
public sealed class NoCleanupMatcher : ICleanupMatcher
{
    public Task<IReadOnlyList<CleanupMatch>> MatchAsync(CleanupRule rule, IReadOnlyCollection<Guid>? itemIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CleanupMatch>>([]);
}
