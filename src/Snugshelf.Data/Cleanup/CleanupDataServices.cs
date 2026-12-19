using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Cleanup;
using Snugshelf.Data.Export;
using Snugshelf.Data.Items;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Data.Cleanup;

/// <summary>Registrierung der Datenschicht der Lösch-Regeln (M4 Welle 0a), aufgerufen aus <c>AddSnugshelfItemPurge</c>.</summary>
public static class CleanupDataServices
{
    public static IServiceCollection AddSnugshelfCleanupData(this IServiceCollection services)
    {
        services.AddSingleton<ICleanupPurgePolicy, NoCleanupPurgePolicy>();
        services.AddSingleton<IKeepExceptions, KeepExceptions>();
        services.AddSingleton<IItemCleanupInfo, ItemCleanupInfo>();
        services.AddSingleton<ICleanupCandidates, CleanupCandidates>();
        services.AddSingleton<ICleanupFileRemovals, CleanupFileRemovals>();
        services.AddSingleton<IItemPurgeParticipant, CleanupPurgeParticipant>();
        services.AddSingleton<IItemMergeParticipant, CleanupMergeParticipant>();
        services.AddSingleton<IUserExportPart, KeepExportPart>();
        services.AddSingleton<IHousekeepingStep, CleanupCandidateRetentionStep>();
        services.AddSingleton<IHousekeepingStep, CleanupRunRetentionStep>();
        services.AddSingleton<IHousekeepingStep, CleanupAuditRetentionStep>();
        services.AddSingleton<IHousekeepingStep, TrashEntryRetentionStep>();
        services.AddSingleton<IHousekeepingStep, ExpiredKeepMarkRetentionStep>();
        return services;
    }
}
