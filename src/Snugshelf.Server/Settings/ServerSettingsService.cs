using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Metadata;
using Snugshelf.Data;
using Entity = Snugshelf.Core.Entities.ServerSettings;

namespace Snugshelf.Server.Settings;

/// <summary>Serverweite Einstellungen aus der DB (D120).</summary>
public sealed record ServerSettingsView(string MetadataLanguage, DateTimeOffset? UpdatedAt)
{
    public static ServerSettingsView From(Entity s) => new(s.MetadataLanguage, s.UpdatedAt);
}

/// <summary>Ersetzt alle Einstellungen. <c>metadataLanguage</c> ist ein Tag wie <c>de</c> oder <c>de-DE</c>.</summary>
public sealed record ServerSettingsUpdate(string MetadataLanguage);

public sealed class ServerSettingsService(IDbContextFactory<SnugshelfDbContext> contexts, TimeProvider time)
{
    public async Task<ServerSettingsView> GetAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await db.ServerSettings.AsNoTracking().SingleAsync(s => s.Id == Entity.SingletonId, cancellationToken).ConfigureAwait(false);
        return ServerSettingsView.From(row);
    }

    /// <summary>
    /// Ungültiger Wert → Fehlertext, sonst gespeichert. Ein Sprachwechsel stößt keinen Refresh an (die WebUI weist auf
    /// „Metadaten aktualisieren“ hin). Gleichzeitiges Ersetzen: der letzte gewinnt.
    /// </summary>
    public async Task<(ServerSettingsView? View, string? Error)> ReplaceAsync(ServerSettingsUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (!MetadataLanguages.IsValid(update.MetadataLanguage))
            return (null, $"metadataLanguage '{update.MetadataLanguage}' is not a language tag like de or de-DE.");
        for (var attempt = 0; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var row = await db.ServerSettings.SingleAsync(s => s.Id == Entity.SingletonId, cancellationToken).ConfigureAwait(false);
            row.MetadataLanguage = update.MetadataLanguage;
            row.UpdatedAt = time.GetUtcNow();
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return (ServerSettingsView.From(row), null);
            }
            catch (DbUpdateConcurrencyException) when (attempt < 2)
            {
            }
        }
    }
}
