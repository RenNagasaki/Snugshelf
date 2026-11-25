using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.Cleanup.Candidates;

/// <summary>Modul-Methode des Plans <c>m4-candidates</c> (Lebenszyklus, Behalten, Hub, Läufe mit Limits, approve/discard, Zeitplan, Restore-Nachlauf). Welle 0: leer, der Plan registriert hier.</summary>
public static class CandidatesModule
{
    public static IServiceCollection AddSnugshelfCleanupCandidates(this IServiceCollection services) => services;
}
