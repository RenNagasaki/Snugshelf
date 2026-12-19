using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Configurations;

// Wiedergabe-Historie und Benutzerstatus (M2 Welle 0a, DATA_MODEL). Beide FKs RESTRICT: Zeilen räumen nur der
// Löschschritt des Users und die Teilnehmer der harten Löschung und des Zusammenführens ab (Data/History).

internal sealed class PlayEventConfiguration : IEntityTypeConfiguration<PlayEvent>
{
    public void Configure(EntityTypeBuilder<PlayEvent> builder)
    {
        // M3.5 (D31, D47): ItemId nur bei Import-Events leer (geparkt).
        builder.ToTable("PlayEvent", t =>
        {
            t.HasCheckConstraint("CK_PlayEvent_ItemOnlyParkedForImport", "\"ItemId\" IS NOT NULL OR \"Origin\" = 'Import'");
            // Import-Events immer mit Quelle und beiden Schlüsseln, sonst greift der Dedupe-Index nicht (D28).
            t.HasCheckConstraint("CK_PlayEvent_ImportKeys",
                "(\"Origin\" = 'Import' AND \"ImportSourceId\" IS NOT NULL AND \"SourceKey\" IS NOT NULL AND \"SourceItemKey\" IS NOT NULL)"
                + " OR (\"Origin\" <> 'Import' AND \"ImportSourceId\" IS NULL)");
        });
        builder.Property(e => e.Origin).HasConversion<string>().HasMaxLength(16);
        builder.HasOne<User>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Item>().WithMany().HasForeignKey(e => e.ItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(e => new { e.ItemId, e.PlayedAt });
        builder.HasIndex(e => new { e.UserId, e.ItemId, e.PlayedAt });
        // M3 Welle 0d: eigene Historie (GET /users/me/history) absteigend nach PlayedAt, dann Id.
        builder.HasIndex(e => new { e.UserId, e.PlayedAt, e.Id });
        // M3 (D28): höchstens ein Event je Session, das Aufräumen der Sessions setzt die Spalte auf null.
        builder.HasOne<PlaybackSession>().WithMany().HasForeignKey(e => e.PlaybackSessionId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(e => e.PlaybackSessionId).IsUnique().HasFilter("\"PlaybackSessionId\" IS NOT NULL")
            .HasDatabaseName("IX_PlayEvent_PerSession");
        // M3.5 (D28, D90): Dedupe der Import-Events, partiell (beide Provider), dazu Offset und Mitziehen geparkter Events.
        builder.Property(e => e.SourceKey).HasMaxLength(512);
        builder.Property(e => e.SourceItemKey).HasMaxLength(512);
        builder.HasOne<ImportSource>().WithMany().HasForeignKey(e => e.ImportSourceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(e => new { e.ImportSourceId, e.UserId, e.SourceKey }).IsUnique()
            .HasFilter("\"ImportSourceId\" IS NOT NULL").HasDatabaseName("IX_PlayEvent_ImportKey");
        builder.HasIndex(e => new { e.ImportSourceId, e.SourceItemKey, e.UserId }).HasDatabaseName("IX_PlayEvent_ImportSourceItem");
    }
}

internal sealed class UserItemStateConfiguration : IEntityTypeConfiguration<UserItemState>
{
    public void Configure(EntityTypeBuilder<UserItemState> builder)
    {
        builder.ToTable("UserItemState");
        builder.HasKey(s => new { s.UserId, s.ItemId });
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Item>().WithMany().HasForeignKey(s => s.ItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(s => new { s.UserId, s.LastPlayedAt });
        builder.HasIndex(s => new { s.ItemId, s.Watched });
        builder.HasIndex(s => new { s.UserId, s.UpdatedAt });
    }
}
