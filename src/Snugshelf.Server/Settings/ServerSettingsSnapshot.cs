using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Http;
using Entity = Snugshelf.Core.Entities.ServerSettings;

namespace Snugshelf.Server.Settings;

/// <summary>
/// Server settings that every response needs (the CSP of <c>SecurityHeaders</c>), read once from the DB and then kept
/// in memory. <see cref="ServerSettingsService.ReplaceAsync"/> calls <see cref="Set"/> after it saved. Without a database
/// (OpenAPI export) or while the read fails (not migrated yet) the default <c>true</c> applies and nothing is cached.
/// <see cref="ContentSecurityPolicyAsync"/> adds what the libraries need (YouTube D155, <c>AddLibraryCspSource</c> of
/// enabled addons): a library being deleted does not count, and <see cref="RefreshLibrarySourcesAsync"/> runs after
/// create, delete and cancel-delete of a library and after an addon was enabled or disabled.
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

    private readonly Lock _gate = new();
    private long _reads;
    private long _required;
    private LibraryPolicies? _policies;

    /// <summary>
    /// The policies of one read, finished for both trailer settings. <paramref name="Read"/> is its number: reads are
    /// numbered before they touch the database, so a higher number never knows less. <paramref name="Unsealed"/> is the
    /// addon registry when it was still open then: the policies lack every addon source and hold until it is sealed.
    /// </summary>
    private sealed record LibraryPolicies(long Read, string WithTrailers, string WithoutTrailers, AddonRegistry? Unsealed);

    /// <summary>The <c>Content-Security-Policy</c> of a response now; never throws because of a failed read.</summary>
    public async ValueTask<string> ContentSecurityPolicyAsync(CancellationToken cancellationToken)
    {
        var trailers = await TrailerEmbedEnabledAsync(cancellationToken).ConfigureAwait(false);
        var policies = Volatile.Read(ref _policies);
        if (policies is null || policies.Read < Volatile.Read(ref _required) || policies.Unsealed is { IsSealed: true })
            policies = await ReadPoliciesAsync(Interlocked.Increment(ref _reads), cancellationToken).ConfigureAwait(false);
        if (policies is null)
            return SnugshelfSecurity.ContentSecurityPolicyFor(trailers, youTubeLibrary: false);
        return trailers ? policies.WithTrailers : policies.WithoutTrailers;
    }

    /// <summary>
    /// Reads the library types in use and the enabled addons again, after a commit that changed one of them. When the read
    /// fails, the last policies stay and the next response reads again.
    /// </summary>
    public async Task RefreshLibrarySourcesAsync(CancellationToken cancellationToken)
    {
        long read;
        lock (_gate)
        {
            read = Interlocked.Increment(ref _reads);
            Volatile.Write(ref _required, read);
        }
        await ReadPoliciesAsync(read, cancellationToken).ConfigureAwait(false);
    }

    private async Task<LibraryPolicies?> ReadPoliciesAsync(long read, CancellationToken cancellationToken)
    {
        var loaded = await TryLoadPoliciesAsync(read, cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            if (loaded is not null && (_policies is null || _policies.Read < read))
                Volatile.Write(ref _policies, loaded);
            return _policies;
        }
    }

    private async Task<LibraryPolicies?> TryLoadPoliciesAsync(long read, CancellationToken cancellationToken)
    {
        try
        {
            var contexts = services.GetService<IDbContextFactory<SnugshelfDbContext>>();
            if (contexts is null)
                return null;
            var registry = services.GetService<AddonRegistry>();
            var isSealed = registry is null || registry.IsSealed;
            List<string> types;
            await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            {
                types = await db.Libraries.AsNoTracking().Where(l => l.DeletingAt == null).Select(l => l.Type).Distinct()
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
            }
            var sources = registry is null || !isSealed ? [] : await AddonSourcesAsync(registry, types, cancellationToken).ConfigureAwait(false);
            var youTube = types.Contains(LibraryTypeNames.YouTube);
            return new LibraryPolicies(read, Policy(trailers: true), Policy(trailers: false), isSealed ? null : registry);

            string Policy(bool trailers) =>
                SnugshelfSecurity.WithSources(SnugshelfSecurity.ContentSecurityPolicyFor(trailers, youTube), sources);
        }
#pragma warning disable CA1031 // A header must never turn a response into a 500; the next request reads again.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    private async Task<IReadOnlyList<AddonCspSource>> AddonSourcesAsync(AddonRegistry registry, List<string> types, CancellationToken cancellationToken)
    {
        var used = registry.Addons.SelectMany(a => a.Contributions.LibraryCspSources.Where(s => types.Contains(s.LibraryType)).Select(s => (a.Id, s.Source))).ToList();
        if (used.Count == 0)
            return [];
        var enabled = await services.GetRequiredService<IAddonAvailability>().ForAsync(AddonContributes.Csp, cancellationToken).ConfigureAwait(false);
        return [.. used.Where(u => enabled.Contains(u.Id)).Select(u => u.Source)];
    }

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
