using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Configurations;

// Wiedergabe (M3 Welle 0a, DATA_MODEL, D80). Alle FKs der Session RESTRICT: Zeilen räumen nur der Löschschritt des
// Users, die Teilnehmer der harten Löschung und des Zusammenführens und housekeeping ab (Data/Playback).

internal sealed class PlaybackSessionConfiguration : IEntityTypeConfiguration<PlaybackSession>
{
    /// <summary>Partieller Filter beider Provider (Bezeichner in doppelten Anführungszeichen).</summary>
    internal const string OpenFilter = "\"EndedAt\" IS NULL";

    public void Configure(EntityTypeBuilder<PlaybackSession> builder)
    {
        builder.ToTable("PlaybackSession");
        builder.Property(s => s.Mode).HasConversion<string>().HasMaxLength(16);
        builder.Property(s => s.EndReason).HasConversion<string>().HasMaxLength(16);
        builder.Property(s => s.Decision).HasMaxLength(PlaybackSession.MaxDecisionLength);
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Device>().WithMany().HasForeignKey(s => s.DeviceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Item>().WithMany().HasForeignKey(s => s.ItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<MediaVersion>().WithMany().HasForeignKey(s => s.MediaVersionId).OnDelete(DeleteBehavior.Restrict);
        // Eine offene Session je Device (D30): Der zweite Start scheitert in der DB, nicht nur im Speicher.
        builder.HasIndex(s => s.DeviceId).IsUnique().HasFilter(OpenFilter).HasDatabaseName("IX_PlaybackSession_OpenPerDevice");
        builder.HasIndex(s => new { s.EndedAt, s.LastStreamedAt });
        builder.HasIndex(s => s.UserId);
        builder.HasIndex(s => s.ItemId);
        builder.HasIndex(s => s.MediaVersionId);
    }
}

internal sealed class UserShowPrefsConfiguration : IEntityTypeConfiguration<UserShowPrefs>
{
    public void Configure(EntityTypeBuilder<UserShowPrefs> builder)
    {
        builder.ToTable("UserShowPrefs");
        builder.HasKey(p => new { p.UserId, p.ShowId });
        builder.Property(p => p.AudioLang).HasMaxLength(UserShowPrefs.MaxLanguageLength);
        builder.Property(p => p.SubtitleMode).HasConversion<string>().HasMaxLength(16);
        builder.Property(p => p.SubtitleLang).HasMaxLength(UserShowPrefs.MaxLanguageLength);
        builder.HasOne<User>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Item>().WithMany().HasForeignKey(p => p.ShowId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(p => p.ShowId);
    }
}
