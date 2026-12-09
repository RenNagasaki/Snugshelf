using Microsoft.EntityFrameworkCore;
using Snugshelf.Data;
using Entity = Snugshelf.Core.Entities.ServerSettings;

namespace Snugshelf.Server.Settings;

/// <summary>
/// Server settings that every response needs (the CSP of <c>SecurityHeaders</c>), read once from the DB and then kept
/// in memory. <see cref="ServerSettingsService.ReplaceAsync"/> calls <see cref="Set"/> after it saved. Without a database
/// (OpenAPI export) or while the read fails (not migrated yet) the default <c>true</c> applies and nothing is cached.
/// </summary>
public sealed class ServerSettingsSnapshot(IServiceProvider services)
{
    private const int Unknown = 0;
    private const int Enabled = 1;
    private const int Disabled = 2;

    private int _trailerEmbed = Unknown;

    public async ValueTask<bool> TrailerEmbedEnabledAsync(CancellationToken cancellationToken)
    {
        var state = Volatile.Read(ref _trailerEmbed);
        if (state != Unknown)
            return state == Enabled;
        var loaded = await TryLoadAsync(cancellationToken).ConfigureAwait(false);
        if (loaded is null)
            return true;
        // A Set during the read wins over the value read before it.
        Interlocked.CompareExchange(ref _trailerEmbed, loaded.Value ? Enabled : Disabled, Unknown);
        return Volatile.Read(ref _trailerEmbed) == Enabled;
    }

    public void Set(bool trailerEmbedEnabled) => Volatile.Write(ref _trailerEmbed, trailerEmbedEnabled ? Enabled : Disabled);

    private async Task<bool?> TryLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Resolved on the call: the OpenAPI export builds this service without valid settings or a database.
            var contexts = services.GetService<IDbContextFactory<SnugshelfDbContext>>();
            if (contexts is null)
                return null;
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            return await db.ServerSettings.AsNoTracking().Where(s => s.Id == Entity.SingletonId)
                .Select(s => (bool?)s.TrailerEmbedEnabled).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A header must never turn a response into a 500; the next request reads again.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }
}
