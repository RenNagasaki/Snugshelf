using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;

namespace Snugshelf.Data.Configurations;

// Bibliotheken und Item-Hierarchie (M1 Welle 0, DATA_MODEL). FKs laut DATA_MODEL „FKs auf Item“ und „FKs auf Library,
// LibraryFolder, MediaVersion“: CASCADE nur für Bestandteile, RESTRICT für alles mit fachlicher Entscheidung (räumt nur
// IItemPurger mit seinen Teilnehmern ab). Enums als Text.

internal sealed class LibraryConfiguration : IEntityTypeConfiguration<Library>
{
    public void Configure(EntityTypeBuilder<Library> builder)
    {
        builder.ToTable("Library");
        builder.Property(l => l.Name).HasMaxLength(Library.MaxNameLength);
        builder.Property(l => l.Type).HasMaxLength(32);
        builder.Property(l => l.RatingCountry).HasMaxLength(2);
        builder.Property(l => l.Settings).HasMaxLength(8000);
        builder.Property(l => l.ScanSchedule).HasMaxLength(100);
        builder.HasMany(l => l.Folders).WithOne().HasForeignKey(f => f.LibraryId).OnDelete(DeleteBehavior.Cascade);
        // Instanz entfernt → Bibliothek ohne *arr (Lösch-Regeln mit DeleteViaArr gehen dann in den DryRun, M4).
    }
}

internal sealed class LibraryFolderConfiguration : IEntityTypeConfiguration<LibraryFolder>
{
    public void Configure(EntityTypeBuilder<LibraryFolder> builder)
    {
        builder.ToTable("LibraryFolder");
        builder.Property(f => f.Path).HasMaxLength(LibraryFolder.MaxPathLength);
        builder.HasIndex(f => f.Path).IsUnique();
    }
}

internal sealed class UserLibraryAccessConfiguration : IEntityTypeConfiguration<UserLibraryAccess>
{
    public void Configure(EntityTypeBuilder<UserLibraryAccess> builder)
    {
        builder.ToTable("UserLibraryAccess");
        builder.HasKey(a => new { a.UserId, a.LibraryId });
        builder.HasIndex(a => a.LibraryId);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Library>().WithMany().HasForeignKey(a => a.LibraryId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ItemConfiguration : IEntityTypeConfiguration<Item>
{
    public void Configure(EntityTypeBuilder<Item> builder)
    {
        builder.ToTable("Item");
        builder.Property(i => i.Kind).HasConversion(k => k.Value, s => ItemKind.FromStored(s)).HasMaxLength(ItemKind.MaxLength);
        builder.Property(i => i.Title).HasMaxLength(Item.MaxTitleLength);
        builder.Property(i => i.SortTitle).HasMaxLength(Item.MaxTitleLength);
        builder.Property(i => i.SortKey).HasMaxLength(Item.MaxSortKeyLength);
        builder.Property(i => i.SearchText).HasMaxLength(Item.MaxSearchTextLength);
        builder.Property(i => i.OriginalTitle).HasMaxLength(Item.MaxTitleLength);
        builder.Property(i => i.AddedAtSource).HasConversion<string>().HasMaxLength(16);
        builder.Property(i => i.AddedAtProvider).HasMaxLength(Item.MaxAddedAtProviderLength);
        builder.Property(i => i.Summary).HasMaxLength(20000);
        builder.Property(i => i.ContentRating).HasMaxLength(64);
        builder.Property(i => i.LockedFields).HasMaxLength(4000);
        builder.Property(i => i.ExtraJson).HasMaxLength(20000);
        builder.Property(i => i.SeriesStatus).HasConversion<string>().HasMaxLength(16);
        builder.Property(i => i.MatchKey).HasMaxLength(Item.MaxMatchKeyLength);
        builder.Property(i => i.OriginalLanguage).HasMaxLength(UiLanguages.MaxCodeLength);
        builder.HasOne<Library>().WithMany().HasForeignKey(i => i.LibraryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Item>().WithMany().HasForeignKey(i => i.ParentId).OnDelete(DeleteBehavior.Restrict);
        // Sortierung `title`, Cursor und A–Z laufen auf SortKey (M2 Welle 0a), Id als letzter Teil des Keysets.
        builder.HasIndex(i => new { i.LibraryId, i.Kind, i.SortKey, i.Id });
        builder.HasIndex(i => new { i.LibraryId, i.Kind, i.AddedAt });
        builder.HasIndex(i => new { i.ParentId, i.IndexNumber });
    }
}

internal sealed class ItemThemeConfiguration : IEntityTypeConfiguration<ItemTheme>
{
    public void Configure(EntityTypeBuilder<ItemTheme> builder)
    {
        builder.ToTable("ItemTheme");
        builder.Property(t => t.Language).HasMaxLength(UiLanguages.MaxCodeLength);
        builder.Property(t => t.State).HasConversion<string>().HasMaxLength(16);
        builder.Property(t => t.SourceName).HasMaxLength(ItemTheme.MaxSourceNameLength);
        builder.Property(t => t.Path).HasMaxLength(MediaFile.MaxPathLength);
        builder.HasOne<Item>().WithMany().HasForeignKey(t => t.ItemId).OnDelete(DeleteBehavior.Cascade);
        // The filtered indexes below serve no plain ItemId lookup (cascade, purge, refresh).
        builder.HasIndex(t => t.ItemId);
        builder.HasIndex(t => new { t.ItemId, t.SourceName }).IsUnique().HasFilter("\"Language\" IS NULL")
            .HasDatabaseName("IX_ItemTheme_NoLanguage");
        builder.HasIndex(t => new { t.ItemId, t.Language, t.SourceName }).IsUnique().HasFilter("\"Language\" IS NOT NULL")
            .HasDatabaseName("IX_ItemTheme_Language");
    }
}

internal sealed class ExternalIdConfiguration : IEntityTypeConfiguration<ExternalId>
{
    public void Configure(EntityTypeBuilder<ExternalId> builder)
    {
        builder.ToTable("ExternalId");
        builder.HasKey(e => new { e.ItemId, e.Provider });
        builder.Property(e => e.Provider).HasMaxLength(ExternalId.MaxProviderLength);
        builder.Property(e => e.Value).HasMaxLength(ExternalId.MaxValueLength);
        builder.HasIndex(e => new { e.Provider, e.Value });
        builder.HasOne<Item>().WithMany().HasForeignKey(e => e.ItemId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ItemImageConfiguration : IEntityTypeConfiguration<ItemImage>
{
    public void Configure(EntityTypeBuilder<ItemImage> builder)
    {
        builder.ToTable("ItemImage");
        builder.Property(i => i.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(i => i.Path).HasMaxLength(1024);
        builder.Property(i => i.BlurHash).HasMaxLength(128);
        builder.HasIndex(i => new { i.ItemId, i.Kind });
        builder.HasOne<Item>().WithMany().HasForeignKey(i => i.ItemId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class MediaVersionConfiguration : IEntityTypeConfiguration<MediaVersion>
{
    public void Configure(EntityTypeBuilder<MediaVersion> builder)
    {
        builder.ToTable("MediaVersion");
        builder.Property(v => v.Name).HasMaxLength(200);
        builder.Property(v => v.Container).HasMaxLength(64);
        builder.Property(v => v.VideoRange).HasMaxLength(32);
        builder.Property(v => v.TrickplaySource).HasMaxLength(Core.Playback.TrickplaySources.MaxLength);
        builder.HasIndex(v => v.ItemId);
        builder.HasOne<Item>().WithMany().HasForeignKey(v => v.ItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(v => v.Files).WithOne().HasForeignKey(f => f.MediaVersionId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class MediaFileConfiguration : IEntityTypeConfiguration<MediaFile>
{
    public void Configure(EntityTypeBuilder<MediaFile> builder)
    {
        builder.ToTable("MediaFile");
        builder.Property(f => f.Path).HasMaxLength(MediaFile.MaxPathLength);
        builder.Property(f => f.Hash).HasMaxLength(128);
        builder.HasIndex(f => f.Path).IsUnique();
        builder.HasIndex(f => f.LibraryFolderId);
        // Teile einer Version (D88): jede Nummer höchstens einmal, Dateien ohne Teil zählen nicht. Der Index des FK bleibt
        // eigens bestehen: Der gefilterte deckt Dateien ohne Teil nicht ab.
        builder.HasIndex(f => f.MediaVersionId);
        builder.HasIndex(f => new { f.MediaVersionId, f.PartNumber }).IsUnique().HasFilter("\"PartNumber\" IS NOT NULL");
        // Ordner entfernt: Dateien bleiben mit MissingSince stehen (ARCHITECTURE §5), deshalb SET NULL statt CASCADE.
        builder.HasOne<LibraryFolder>().WithMany().HasForeignKey(f => f.LibraryFolderId).OnDelete(DeleteBehavior.SetNull);
        builder.HasMany(f => f.Streams).WithOne().HasForeignKey(s => s.MediaFileId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class MediaStreamConfiguration : IEntityTypeConfiguration<MediaStream>
{
    public void Configure(EntityTypeBuilder<MediaStream> builder)
    {
        builder.ToTable("MediaStream");
        builder.Property(s => s.Type).HasConversion<string>().HasMaxLength(16);
        builder.Property(s => s.Codec).HasMaxLength(64);
        builder.Property(s => s.Language).HasMaxLength(35);
        builder.Property(s => s.Title).HasMaxLength(500);
        builder.Property(s => s.ExternalPath).HasMaxLength(MediaFile.MaxPathLength);
        builder.Property(s => s.Profile).HasMaxLength(64);
        builder.HasIndex(s => new { s.MediaFileId, s.Index });
    }
}

internal sealed class ArrInstanceConfiguration : IEntityTypeConfiguration<ArrInstance>
{
    public void Configure(EntityTypeBuilder<ArrInstance> builder)
    {
        builder.ToTable("ArrInstance");
        builder.Property(a => a.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(a => a.Name).HasMaxLength(200);
        builder.Property(a => a.BaseUrl).HasMaxLength(2048);
        builder.Property(a => a.ApiKeyEncrypted).HasMaxLength(4000);
        builder.Property(a => a.PathMappings).HasMaxLength(8000);
        builder.Property(a => a.WebhookSecretHash).HasMaxLength(512);
    }
}

internal sealed class ArrRequestTargetConfiguration : IEntityTypeConfiguration<ArrRequestTarget>
{
    internal const string DefaultFilter = "\"IsDefault\"";

    private static readonly ValueComparer<List<int>> IntListComparer = new(
        (a, b) => a!.SequenceEqual(b!), list => list.Aggregate(0, (hash, value) => HashCode.Combine(hash, value)), list => list.ToList());

    public void Configure(EntityTypeBuilder<ArrRequestTarget> builder)
    {
        builder.ToTable("ArrRequestTarget");
        builder.HasOne<ArrInstance>().WithMany().HasForeignKey(t => t.ArrInstanceId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(t => t.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(t => t.Name).HasMaxLength(ArrRequestTarget.MaxNameLength);
        builder.Property(t => t.RootFolderPath).HasMaxLength(ArrRequestTarget.MaxRootFolderLength);
        builder.Property(t => t.AnimeRootFolderPath).HasMaxLength(ArrRequestTarget.MaxRootFolderLength);
        builder.Property(t => t.MinimumAvailability).HasConversion<string>().HasMaxLength(16);
        builder.Property(t => t.SeriesType).HasConversion<string>().HasMaxLength(16);
        builder.Property(t => t.Tags).HasMaxLength(4000).HasConversion(IntListToJson(), IntListComparer);
        builder.Property(t => t.AnimeTags).HasMaxLength(4000).HasConversion(IntListToJson(), IntListComparer);
        builder.HasIndex(t => new { t.ArrInstanceId, t.Name }).IsUnique();
        builder.HasIndex(t => new { t.Kind, t.Is4K }, "IX_ArrRequestTarget_DefaultPerKind").IsUnique().HasFilter(DefaultFilter);
    }

    private static ValueConverter<List<int>, string> IntListToJson() => new(
        list => JsonSerializer.Serialize(list, (JsonSerializerOptions?)null),
        json => JsonSerializer.Deserialize<List<int>>(json, (JsonSerializerOptions?)null) ?? new List<int>());
}
