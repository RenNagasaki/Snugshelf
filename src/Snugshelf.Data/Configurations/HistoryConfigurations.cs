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
        builder.ToTable("PlayEvent");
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
    }
}
