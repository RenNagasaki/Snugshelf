using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Configurations;

// Live TV (LIVE_TV "Contracts for wave 0", D136). Enums as text; WeekDays as an int bit mask.

internal sealed class ChannelConfiguration : IEntityTypeConfiguration<Channel>
{
    public void Configure(EntityTypeBuilder<Channel> builder)
    {
        builder.ToTable("Channel");
        builder.Property(c => c.Name).HasMaxLength(Channel.MaxNameLength);
        builder.Property(c => c.Description).HasMaxLength(Channel.MaxDescriptionLength);
        builder.Property(c => c.Visibility).HasConversion<string>().HasMaxLength(16);
        builder.Property(c => c.Playback).HasConversion<string>().HasMaxLength(16);
        builder.Property(c => c.TimeZone).HasMaxLength(Channel.MaxTimeZoneLength);
        builder.Property(c => c.ProfileKey).HasMaxLength(Channel.MaxProfileKeyLength);
        builder.Property(c => c.LowProfileKey).HasMaxLength(Channel.MaxProfileKeyLength);
        builder.Property(c => c.AudioLanguage).HasMaxLength(UserShowPrefs.MaxLanguageLength);
        builder.Property(c => c.SubtitleRule).HasConversion<string>().HasMaxLength(16);
        builder.Property(c => c.SubtitleLanguage).HasMaxLength(UserShowPrefs.MaxLanguageLength);
        builder.Property(c => c.LogoHash).HasMaxLength(Channel.MaxLogoHashLength);
        builder.Property(c => c.LogoPosition).HasConversion<string>().HasMaxLength(16);
        builder.Property(c => c.LogoMode).HasConversion<string>().HasMaxLength(16);
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.OwnerUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(c => c.Number).IsUnique();
        builder.HasIndex(c => c.OwnerUserId);
    }
}

internal sealed class ChannelMemberConfiguration : IEntityTypeConfiguration<ChannelMember>
{
    public void Configure(EntityTypeBuilder<ChannelMember> builder)
    {
        builder.ToTable("ChannelMember");
        builder.HasKey(m => new { m.ChannelId, m.UserId });
        builder.HasOne<Channel>().WithMany().HasForeignKey(m => m.ChannelId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(m => m.UserId);
    }
}

internal sealed class ChannelLibraryConfiguration : IEntityTypeConfiguration<ChannelLibrary>
{
    public void Configure(EntityTypeBuilder<ChannelLibrary> builder)
    {
        builder.ToTable("ChannelLibrary");
        builder.HasKey(l => new { l.ChannelId, l.LibraryId });
        builder.HasOne<Channel>().WithMany().HasForeignKey(l => l.ChannelId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Library>().WithMany().HasForeignKey(l => l.LibraryId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(l => l.LibraryId);
    }
}

internal sealed class ScheduleBlockConfiguration : IEntityTypeConfiguration<ScheduleBlock>
{
    public void Configure(EntityTypeBuilder<ScheduleBlock> builder)
    {
        builder.ToTable("ScheduleBlock");
        builder.Property(b => b.Name).HasMaxLength(ScheduleBlock.MaxNameLength);
        builder.HasOne<Channel>().WithMany().HasForeignKey(b => b.ChannelId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(b => new { b.ChannelId, b.Index }).IsUnique();
    }
}

internal sealed class ScheduleEntryConfiguration : IEntityTypeConfiguration<ScheduleEntry>
{
    public void Configure(EntityTypeBuilder<ScheduleEntry> builder)
    {
        builder.ToTable("ScheduleEntry");
        builder.Property(e => e.SourceKind).HasConversion<string>().HasMaxLength(16);
        builder.Property(e => e.Order).HasConversion<string>().HasMaxLength(16);
        builder.Property(e => e.PlayMode).HasConversion<string>().HasMaxLength(16);
        builder.Property(e => e.CustomTitle).HasMaxLength(ScheduleEntry.MaxCustomTitleLength);
        builder.HasOne<ScheduleBlock>().WithMany().HasForeignKey(e => e.BlockId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Item>().WithMany().HasForeignKey(e => e.SourceItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Playlist>().WithMany().HasForeignKey(e => e.SourcePlaylistId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(e => new { e.BlockId, e.Index }).IsUnique();
        builder.HasIndex(e => e.SourceItemId);
        builder.HasIndex(e => e.SourcePlaylistId);
    }
}

internal sealed class SourcePositionConfiguration : IEntityTypeConfiguration<SourcePosition>
{
    public void Configure(EntityTypeBuilder<SourcePosition> builder)
    {
        builder.ToTable("SourcePosition");
        builder.HasKey(p => p.EntryId);
        builder.HasOne<ScheduleEntry>().WithOne().HasForeignKey<SourcePosition>(p => p.EntryId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class FillerPresetConfiguration : IEntityTypeConfiguration<FillerPreset>
{
    public void Configure(EntityTypeBuilder<FillerPreset> builder)
    {
        builder.ToTable("FillerPreset");
        builder.Property(p => p.Name).HasMaxLength(FillerPreset.MaxNameLength);
        builder.Property(p => p.Role).HasConversion<string>().HasMaxLength(16);
        builder.Property(p => p.Condition).HasConversion<string>().HasMaxLength(16);
        builder.Property(p => p.MidRollMode).HasConversion<string>().HasMaxLength(16);
        builder.Property(p => p.Order).HasConversion<string>().HasMaxLength(16);
        builder.Property(p => p.ClipTag).HasMaxLength(ClipTag.MaxTagLength);
        builder.HasOne<User>().WithMany().HasForeignKey(p => p.OwnerUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Library>().WithMany().HasForeignKey(p => p.ClipLibraryId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(p => p.OwnerUserId);
        builder.HasIndex(p => p.ClipLibraryId);
    }
}

internal sealed class ChannelFillerConfiguration : IEntityTypeConfiguration<ChannelFiller>
{
    public void Configure(EntityTypeBuilder<ChannelFiller> builder)
    {
        builder.ToTable("ChannelFiller");
        builder.Property(f => f.Role).HasConversion<string>().HasMaxLength(16);
        builder.HasOne<Channel>().WithMany().HasForeignKey(f => f.ChannelId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FillerPreset>().WithMany().HasForeignKey(f => f.FillerPresetId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ScheduleBlock>().WithMany().HasForeignKey(f => f.BlockId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(f => new { f.ChannelId, f.Role }).IsUnique().HasFilter("\"BlockId\" IS NULL")
            .HasDatabaseName("IX_ChannelFiller_ChannelWide");
        builder.HasIndex(f => new { f.ChannelId, f.Role, f.BlockId }).IsUnique().HasFilter("\"BlockId\" IS NOT NULL")
            .HasDatabaseName("IX_ChannelFiller_PerBlock");
        builder.HasIndex(f => f.FillerPresetId);
        builder.HasIndex(f => f.BlockId);
    }
}

internal sealed class ChannelProgramConfiguration : IEntityTypeConfiguration<ChannelProgram>
{
    public void Configure(EntityTypeBuilder<ChannelProgram> builder)
    {
        builder.ToTable("ChannelProgram");
        builder.Property(p => p.Id).ValueGeneratedOnAdd();
        builder.Property(p => p.Role).HasConversion<string>().HasMaxLength(16);
        builder.Property(p => p.Title).HasMaxLength(ChannelProgram.MaxTitleLength);
        builder.HasOne<Channel>().WithMany().HasForeignKey(p => p.ChannelId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Item>().WithMany().HasForeignKey(p => p.ItemId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<MediaVersion>().WithMany().HasForeignKey(p => p.MediaVersionId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<ScheduleEntry>().WithMany().HasForeignKey(p => p.EntryId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(p => new { p.ChannelId, p.StartsAt }).IsUnique();
        builder.HasIndex(p => new { p.ChannelId, p.EndsAt });
        builder.HasIndex(p => p.ItemId);
        builder.HasIndex(p => p.MediaVersionId);
        builder.HasIndex(p => p.EntryId);
    }
}

internal sealed class MediaChapterConfiguration : IEntityTypeConfiguration<MediaChapter>
{
    public void Configure(EntityTypeBuilder<MediaChapter> builder)
    {
        builder.ToTable("MediaChapter");
        builder.Property(c => c.Id).ValueGeneratedOnAdd();
        builder.Property(c => c.Title).HasMaxLength(MediaChapter.MaxTitleLength);
        builder.HasOne<MediaFile>().WithMany().HasForeignKey(c => c.MediaFileId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(c => new { c.MediaFileId, c.Index }).IsUnique();
    }
}

internal sealed class ChannelAudioPinConfiguration : IEntityTypeConfiguration<ChannelAudioPin>
{
    public void Configure(EntityTypeBuilder<ChannelAudioPin> builder)
    {
        builder.ToTable("ChannelAudioPin");
        builder.Property(p => p.Language).HasMaxLength(ChannelAudioPin.MaxLanguageLength);
        builder.Property(p => p.Title).HasMaxLength(ChannelAudioPin.MaxTitleLength);
        builder.HasOne<Channel>().WithMany().HasForeignKey(p => p.ChannelId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Item>().WithMany().HasForeignKey(p => p.ItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(p => new { p.ChannelId, p.ItemId }).IsUnique();
        builder.HasIndex(p => p.ItemId);
    }
}

internal sealed class ClipTagConfiguration : IEntityTypeConfiguration<ClipTag>
{
    public void Configure(EntityTypeBuilder<ClipTag> builder)
    {
        builder.ToTable("ClipTag");
        builder.HasKey(t => new { t.ItemId, t.Tag });
        builder.Property(t => t.Tag).HasMaxLength(ClipTag.MaxTagLength);
        builder.Property(t => t.Source).HasConversion<string>().HasMaxLength(16);
        builder.HasOne<Item>().WithMany().HasForeignKey(t => t.ItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(t => t.Tag);
    }
}
