using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Configurations;

// Playback (M3 wave 0a, DATA_MODEL, D80). Every session FK except ChannelId (SET NULL, D136) is RESTRICT: only the user
// deletion step, the purge and merge participants and housekeeping remove rows (Data/Playback).

internal sealed class PlaybackSessionConfiguration : IEntityTypeConfiguration<PlaybackSession>
{
    /// <summary>Partieller Filter beider Provider (Bezeichner in doppelten Anführungszeichen).</summary>
    internal const string OpenNotPreloadedFilter = "\"EndedAt\" IS NULL AND \"Role\" <> 'Preloaded'";

    internal const string OpenPreloadedFilter = "\"EndedAt\" IS NULL AND \"Role\" = 'Preloaded'";

    public void Configure(EntityTypeBuilder<PlaybackSession> builder)
    {
        builder.ToTable("PlaybackSession");
        builder.Property(s => s.Mode).HasConversion<string>().HasMaxLength(16);
        builder.Property(s => s.EndReason).HasConversion<string>().HasMaxLength(16);
        builder.Property(s => s.Decision).HasMaxLength(PlaybackSession.MaxDecisionLength);
        builder.Property(s => s.Role).HasConversion<string>().HasMaxLength(16);
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Device>().WithMany().HasForeignKey(s => s.DeviceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Item>().WithMany().HasForeignKey(s => s.ItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<MediaVersion>().WithMany().HasForeignKey(s => s.MediaVersionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Channel>().WithMany().HasForeignKey(s => s.ChannelId).OnDelete(DeleteBehavior.SetNull);
        // One open session per device (D30, D136): the second start fails in the DB, not only in memory. A preloaded
        // session is the only exception, at most one of them per device.
        builder.HasIndex(s => s.DeviceId, "IX_PlaybackSession_OpenPerDevice").IsUnique().HasFilter(OpenNotPreloadedFilter);
        builder.HasIndex(s => s.DeviceId, "IX_PlaybackSession_PreloadPerDevice").IsUnique().HasFilter(OpenPreloadedFilter);
        builder.HasIndex(s => new { s.EndedAt, s.LastStreamedAt });
        builder.HasIndex(s => s.UserId);
        builder.HasIndex(s => s.ItemId);
        builder.HasIndex(s => s.MediaVersionId);
        builder.HasIndex(s => s.ChannelId);
        builder.HasIndex(s => s.ViewerId);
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
