using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;

namespace Snugshelf.Data;

/// <summary>
/// Gemeinsames Modell beider Provider (DATABASE.md). Modell-Regeln: GUIDv7-Schlüssel (<see cref="Entity"/>),
/// <see cref="DateTimeOffset"/> nur in UTC und auf Mikrosekunden gekürzt (Postgres speichert nicht feiner, sonst
/// weicht der Wert im Speicher vom gelesenen ab), <see cref="IVersioned.Version"/> als Concurrency Token, das beim Speichern
/// steigt. Keine Datenbank-Enums, keine Array-Spalten. Danach passt der Provider das Modell an. <paramref name="time"/> stamps
/// <see cref="Item.UpdatedAt"/>, <see cref="UserItemState.UpdatedAt"/> and <see cref="User.AccessChangedAt"/> of new users at
/// <c>SaveChanges</c> (D157 (1)), default <see cref="TimeProvider.System"/>.
/// </summary>
public sealed class SnugshelfDbContext(DbContextOptions<SnugshelfDbContext> options, IDatabaseProvider provider, TimeProvider? time = null) : DbContext(options)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public DbSet<DatabaseInfo> DatabaseInfo => Set<DatabaseInfo>();

    public DbSet<AdminNotice> AdminNotices => Set<AdminNotice>();

    public DbSet<Appearance> Appearance => Set<Appearance>();

    public DbSet<ServerSettings> ServerSettings => Set<ServerSettings>();

    public DbSet<User> Users => Set<User>();

    public DbSet<Device> Devices => Set<Device>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();

    public DbSet<DeviceCode> DeviceCodes => Set<DeviceCode>();

    public DbSet<SecurityAudit> SecurityAudits => Set<SecurityAudit>();

    public DbSet<Invitation> Invitations => Set<Invitation>();

    public DbSet<PasswordResetCode> PasswordResetCodes => Set<PasswordResetCode>();

    public DbSet<Library> Libraries => Set<Library>();

    public DbSet<LibraryFolder> LibraryFolders => Set<LibraryFolder>();

    public DbSet<UserLibraryAccess> UserLibraryAccess => Set<UserLibraryAccess>();

    public DbSet<Item> Items => Set<Item>();

    public DbSet<ExternalId> ExternalIds => Set<ExternalId>();

    public DbSet<ItemImage> ItemImages => Set<ItemImage>();

    public DbSet<ItemTheme> ItemThemes => Set<ItemTheme>();

    public DbSet<MediaVersion> MediaVersions => Set<MediaVersion>();

    public DbSet<MediaFile> MediaFiles => Set<MediaFile>();

    public DbSet<MediaStream> MediaStreams => Set<MediaStream>();

    public DbSet<Job> Jobs => Set<Job>();

    public DbSet<ExternalService> ExternalServices => Set<ExternalService>();

    public DbSet<ExternalServiceTarget> ExternalServiceTargets => Set<ExternalServiceTarget>();

    public DbSet<Genre> Genres => Set<Genre>();

    public DbSet<ItemGenre> ItemGenres => Set<ItemGenre>();

    public DbSet<Tag> Tags => Set<Tag>();

    public DbSet<ItemTag> ItemTags => Set<ItemTag>();

    public DbSet<Person> People => Set<Person>();

    public DbSet<Credit> Credits => Set<Credit>();

    public DbSet<Collection> Collections => Set<Collection>();

    public DbSet<ItemCollection> ItemCollections => Set<ItemCollection>();

    public DbSet<PlayEvent> PlayEvents => Set<PlayEvent>();

    public DbSet<UserItemState> UserItemStates => Set<UserItemState>();

    public DbSet<PlaybackSession> PlaybackSessions => Set<PlaybackSession>();

    /// <summary>
    /// Meldungen über beendete, gelöschte oder umgehängte Sessions dieses Kontexts (D81, B-4). Teilnehmer und Schritte
    /// schreiben hinein, der Aufrufer gibt sie nach dem Commit an <c>ISessionRegistry.ApplyEnded</c>.
    /// </summary>
    public Playback.ISessionEndings SessionEndings { get; } = new Playback.SessionEndings();

    /// <summary>
    /// Channel rebuilds recorded by purge participants in this context (D136); the caller drains them after the commit
    /// and hands them to <c>IChannelScheduleRequests</c>.
    /// </summary>
    public LiveTv.IChannelRebuilds ChannelRebuilds { get; } = new LiveTv.ChannelRebuilds();

    public DbSet<UserShowPrefs> UserShowPrefs => Set<UserShowPrefs>();

    public DbSet<ImportSource> ImportSources => Set<ImportSource>();

    public DbSet<ImportSourceLibrary> ImportSourceLibraries => Set<ImportSourceLibrary>();

    public DbSet<ImportAccountMap> ImportAccountMaps => Set<ImportAccountMap>();

    public DbSet<ImportSourceItem> ImportSourceItems => Set<ImportSourceItem>();

    public DbSet<ImportSourceItemKey> ImportSourceItemKeys => Set<ImportSourceItemKey>();

    public DbSet<ImportRecord> ImportRecords => Set<ImportRecord>();

    public DbSet<ImportRun> ImportRuns => Set<ImportRun>();

    public DbSet<CleanupRule> CleanupRules => Set<CleanupRule>();

    public DbSet<CleanupRuleLibrary> CleanupRuleLibraries => Set<CleanupRuleLibrary>();

    public DbSet<CleanupRuleUser> CleanupRuleUsers => Set<CleanupRuleUser>();

    public DbSet<CleanupRun> CleanupRuns => Set<CleanupRun>();

    public DbSet<CleanupRunItem> CleanupRunItems => Set<CleanupRunItem>();

    public DbSet<CleanupCandidate> CleanupCandidates => Set<CleanupCandidate>();

    public DbSet<CleanupCandidateRule> CleanupCandidateRules => Set<CleanupCandidateRule>();

    public DbSet<CleanupAuditEntry> CleanupAuditEntries => Set<CleanupAuditEntry>();

    public DbSet<KeepMark> KeepMarks => Set<KeepMark>();

    public DbSet<TrashEntry> TrashEntries => Set<TrashEntry>();

    public DbSet<ExternalPendingAction> ExternalPendingActions => Set<ExternalPendingAction>();

    public DbSet<Playlist> Playlists => Set<Playlist>();

    public DbSet<WatchlistWish> WatchlistWishes => Set<WatchlistWish>();

    public DbSet<MediaRequest> MediaRequests => Set<MediaRequest>();

    public DbSet<ExternalHolding> ExternalHoldings => Set<ExternalHolding>();

    public DbSet<ExternalHoldingCatalogueId> ExternalHoldingCatalogueIds => Set<ExternalHoldingCatalogueId>();

    public DbSet<PlaylistEntry> PlaylistEntries => Set<PlaylistEntry>();

    public DbSet<Channel> Channels => Set<Channel>();

    public DbSet<ChannelMember> ChannelMembers => Set<ChannelMember>();

    public DbSet<ChannelLibrary> ChannelLibraries => Set<ChannelLibrary>();

    public DbSet<ScheduleBlock> ScheduleBlocks => Set<ScheduleBlock>();

    public DbSet<ScheduleEntry> ScheduleEntries => Set<ScheduleEntry>();

    public DbSet<SourcePosition> SourcePositions => Set<SourcePosition>();

    public DbSet<FillerPreset> FillerPresets => Set<FillerPreset>();

    public DbSet<ChannelFiller> ChannelFillers => Set<ChannelFiller>();

    public DbSet<ChannelProgram> ChannelPrograms => Set<ChannelProgram>();

    public DbSet<MediaChapter> MediaChapters => Set<MediaChapter>();

    public DbSet<ClipTag> ClipTags => Set<ClipTag>();

    public DbSet<ChannelAudioPin> ChannelAudioPins => Set<ChannelAudioPin>();

    public DbSet<ItemReview> ItemReviews => Set<ItemReview>();

    public DbSet<Recommendation> Recommendations => Set<Recommendation>();

    public DbSet<UserNotification> UserNotifications => Set<UserNotification>();

    public DbSet<YouTubeAccountLink> YouTubeAccountLinks => Set<YouTubeAccountLink>();

    public DbSet<YouTubeChannelMute> YouTubeChannelMutes => Set<YouTubeChannelMute>();

    public DbSet<YouTubeSeenVideo> YouTubeSeenVideos => Set<YouTubeSeenVideo>();

    public DbSet<FeedSource> FeedSources => Set<FeedSource>();

    public DbSet<FeedFollow> FeedFollows => Set<FeedFollow>();

    public DbSet<FeedEntry> FeedEntries => Set<FeedEntry>();

    public DbSet<FeedEntryState> FeedEntryStates => Set<FeedEntryState>();

    public DbSet<UserBlock> UserBlocks => Set<UserBlock>();

    public DbSet<AddonState> AddonStates => Set<AddonState>();

    public DbSet<AddonData> AddonData => Set<AddonData>();

    public DbSet<AddonRepository> AddonRepositories => Set<AddonRepository>();

    public DbSet<AddonPublisherKey> AddonPublisherKeys => Set<AddonPublisherKey>();

    public DbSet<ClientCatalogue> ClientCatalogues => Set<ClientCatalogue>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcDateTimeOffsetConverter>();
        provider.ConfigureConventions(configurationBuilder);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SnugshelfDbContext).Assembly);

        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            if (typeof(Entity).IsAssignableFrom(entity.ClrType))
                modelBuilder.Entity(entity.ClrType).Property(nameof(Entity.Id)).ValueGeneratedNever();
            if (typeof(IVersioned).IsAssignableFrom(entity.ClrType))
                modelBuilder.Entity(entity.ClrType).Property(nameof(IVersioned.Version)).IsConcurrencyToken();
        }

        provider.CustomizeModel(modelBuilder);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        PrepareForSave();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        PrepareForSave();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void PrepareForSave()
    {
        var now = TruncateToMicroseconds(_time.GetUtcNow());
        StampItemsOfChangedImages(now);
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
                continue;
            if (entry.State == EntityState.Modified && entry.Entity is IVersioned versioned)
                versioned.Version++;
            switch (entry.Entity)
            {
                case Item item:
                    ApplyTextKeys(item);
                    item.UpdatedAt = now;
                    break;
                case Person person:
                    ApplySearchKey(person);
                    break;
                case UserItemState state:
                    state.UpdatedAt = now;
                    break;
                case CleanupCandidate candidate:
                    candidate.ChangedAt = now;
                    break;
                case User user when entry.State == EntityState.Added:
                    user.AccessChangedAt = now;
                    break;
            }
            foreach (var property in entry.Properties)
            {
                if (property.CurrentValue is DateTimeOffset value && value.Ticks % TimeSpan.TicksPerMicrosecond != 0)
                    property.CurrentValue = TruncateToMicroseconds(value);
            }
        }
    }

    /// <summary>
    /// An image row has no change time of its own: a changed image moves <see cref="Item.UpdatedAt"/> of its tracked item, so
    /// <c>updatedSince</c> sees a new poster (D157 (2)). The writers (refresh) always track the item they change images of.
    /// A changed <see cref="ItemTheme"/> row does the same, as the theme columns on the item did before D162.
    /// </summary>
    private void StampItemsOfChangedImages(DateTimeOffset now)
    {
        HashSet<Guid>? changed = null;
        foreach (var entry in ChangeTracker.Entries<ItemImage>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
                (changed ??= []).Add(entry.Entity.ItemId);
        }
        foreach (var entry in ChangeTracker.Entries<ItemTheme>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
                (changed ??= []).Add(entry.Entity.ItemId);
        }
        if (changed is null)
            return;
        foreach (var entry in ChangeTracker.Entries<Item>())
        {
            if (entry.State == EntityState.Unchanged && changed.Contains(entry.Entity.Id))
                entry.Property(i => i.UpdatedAt).CurrentValue = now;
        }
    }

    /// <summary>
    /// <see cref="Item.SortKey"/> und <see cref="Item.SearchText"/> aus den Titeln (M2 Welle 0a). Eine Stelle für alle
    /// Schreibwege über den Kontext; <c>ExecuteUpdate</c> auf Titel gibt es nicht.
    /// </summary>
    public static void ApplyTextKeys(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var sortKey = Clip(TextKeys.SortKey(item.SortTitle), Item.MaxSortKeyLength);
        if (!string.Equals(item.SortKey, sortKey, StringComparison.Ordinal))
            item.SortKey = sortKey;
        var searchText = Clip(TextKeys.SearchText(item.Title, item.OriginalTitle, item.SortTitle), Item.MaxSearchTextLength);
        if (!string.Equals(item.SearchText, searchText, StringComparison.Ordinal))
            item.SearchText = searchText;
    }

    /// <summary><see cref="Person.SearchKey"/> aus dem Namen (D124), Wörter wie bei der Item-Suche (<c>SearchTerms</c>).</summary>
    public static void ApplySearchKey(Person person)
    {
        ArgumentNullException.ThrowIfNull(person);
        var key = Clip(TextKeys.WordKey(person.Name), Person.MaxSearchKeyLength);
        if (!string.Equals(person.SearchKey, key, StringComparison.Ordinal))
            person.SearchKey = key;
    }

    private static string Clip(string value, int length) => value.Length <= length ? value : value[..length];

    /// <summary>Kürzt auf Mikrosekunden wie beim Speichern, für Schreibwege an <c>SaveChanges</c> vorbei (<c>ExecuteUpdate</c>).</summary>
    public static DateTimeOffset TruncateToMicroseconds(DateTimeOffset value) =>
        value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMicrosecond));
}

/// <summary>Speichert jeden Zeitpunkt in UTC (Npgsql verlangt für <c>timestamptz</c> ohnehin Offset 0).</summary>
public sealed class UtcDateTimeOffsetConverter() : ValueConverter<DateTimeOffset, DateTimeOffset>(v => v.ToUniversalTime(), v => v.ToUniversalTime());
