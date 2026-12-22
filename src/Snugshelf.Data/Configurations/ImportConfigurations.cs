using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Configurations;

// Import der Wiedergabe-Historie (M3.5 Welle 0, DATA_MODEL „Import und Integrationen“). FKs laut der Liste dort:
// RESTRICT auf Item und ImportSource (nur Purger, Teilnehmer und Archivieren), CASCADE für Bestandteile.

internal sealed class ImportSourceConfiguration : IEntityTypeConfiguration<ImportSource>
{
    public void Configure(EntityTypeBuilder<ImportSource> builder)
    {
        builder.ToTable("ImportSource");
        builder.Property(s => s.Type).HasMaxLength(ImportSource.MaxTypeLength);
        builder.Property(s => s.Name).HasMaxLength(200);
        builder.Property(s => s.SourceInstanceKey).HasMaxLength(256);
        builder.Property(s => s.ConfigEncrypted).HasMaxLength(8000);
        builder.Property(s => s.PathMappings).HasMaxLength(8000);
        builder.Property(s => s.Schedule).HasMaxLength(128);
        builder.Property(s => s.Platform).HasConversion<string>().HasMaxLength(16);
        // D46: über alle Quellen eindeutig, archivierte eingeschlossen.
        builder.HasIndex(s => new { s.Type, s.SourceInstanceKey }).IsUnique();
    }
}

internal sealed class ImportSourceLibraryConfiguration : IEntityTypeConfiguration<ImportSourceLibrary>
{
    public void Configure(EntityTypeBuilder<ImportSourceLibrary> builder)
    {
        builder.ToTable("ImportSourceLibrary");
        builder.HasKey(l => new { l.ImportSourceId, l.SourceLibraryKey });
        builder.Property(l => l.SourceLibraryKey).HasMaxLength(256);
        builder.HasOne<ImportSource>().WithMany().HasForeignKey(l => l.ImportSourceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Library>().WithMany().HasForeignKey(l => l.LibraryId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(l => l.LibraryId);
    }
}

internal sealed class ImportAccountMapConfiguration : IEntityTypeConfiguration<ImportAccountMap>
{
    public void Configure(EntityTypeBuilder<ImportAccountMap> builder)
    {
        builder.ToTable("ImportAccountMap");
        builder.HasKey(m => new { m.ImportSourceId, m.SourceAccountKey });
        builder.Property(m => m.SourceAccountKey).HasMaxLength(256);
        builder.HasOne<ImportSource>().WithMany().HasForeignKey(m => m.ImportSourceId).OnDelete(DeleteBehavior.Cascade);
        // D37: Löschen eines Users = „überspringen“.
        builder.HasOne<User>().WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(m => m.UserId);
    }
}

internal sealed class ImportSourceItemConfiguration : IEntityTypeConfiguration<ImportSourceItem>
{
    public void Configure(EntityTypeBuilder<ImportSourceItem> builder)
    {
        builder.ToTable("ImportSourceItem", t => t.HasCheckConstraint("CK_ImportSourceItem_MatchedHasItem",
            "(\"Status\" = 'Matched' AND \"ItemId\" IS NOT NULL) OR (\"Status\" <> 'Matched' AND \"ItemId\" IS NULL)"));
        builder.Property(i => i.SourceItemKey).HasMaxLength(512);
        builder.Property(i => i.SourceLibraryKey).HasMaxLength(256);
        builder.Property(i => i.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(i => i.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(i => i.MatchedBy).HasConversion<string>().HasMaxLength(16);
        builder.Property(i => i.SourceExternalIds).HasMaxLength(8000);
        builder.Property(i => i.SourcePath).HasMaxLength(LibraryFolder.MaxPathLength);
        builder.Property(i => i.IdentityHash).HasMaxLength(128);
        builder.Property(i => i.Title).HasMaxLength(500);
        builder.HasOne<ImportSource>().WithMany().HasForeignKey(i => i.ImportSourceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Item>().WithMany().HasForeignKey(i => i.ItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(i => new { i.ImportSourceId, i.SourceItemKey }).IsUnique();
        builder.HasIndex(i => new { i.ImportSourceId, i.Status });
        builder.HasIndex(i => new { i.ImportSourceId, i.SourcePath });
        builder.HasIndex(i => i.ItemId);
    }
}

internal sealed class ImportSourceItemKeyConfiguration : IEntityTypeConfiguration<ImportSourceItemKey>
{
    public void Configure(EntityTypeBuilder<ImportSourceItemKey> builder)
    {
        builder.ToTable("ImportSourceItemKey");
        builder.HasKey(k => new { k.ImportSourceItemId, k.Provider, k.Value });
        builder.Property(k => k.Provider).HasMaxLength(32);
        builder.Property(k => k.Value).HasMaxLength(256);
        builder.HasOne<ImportSourceItem>().WithMany().HasForeignKey(k => k.ImportSourceItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(k => new { k.Provider, k.Value });
    }
}

internal sealed class ImportRecordConfiguration : IEntityTypeConfiguration<ImportRecord>
{
    public void Configure(EntityTypeBuilder<ImportRecord> builder)
    {
        builder.ToTable("ImportRecord");
        builder.HasKey(r => new { r.ImportSourceItemId, r.UserId });
        builder.Property(r => r.Hash).HasMaxLength(128);
        builder.Property(r => r.SourceState).HasMaxLength(4000);
        builder.HasOne<ImportSourceItem>().WithMany().HasForeignKey(r => r.ImportSourceItemId).OnDelete(DeleteBehavior.Cascade);
        // D37: ImportRecord fällt mit dem User.
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(r => r.UserId);
    }
}

internal sealed class ImportRunConfiguration : IEntityTypeConfiguration<ImportRun>
{
    public void Configure(EntityTypeBuilder<ImportRun> builder)
    {
        builder.ToTable("ImportRun");
        builder.Property(r => r.Trigger).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(16);
        builder.HasOne<ImportSource>().WithMany().HasForeignKey(r => r.ImportSourceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Job>().WithMany().HasForeignKey(r => r.JobId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(r => new { r.ImportSourceId, r.StartedAt });
    }
}
