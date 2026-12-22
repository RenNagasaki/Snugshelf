using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Configurations;

// Neutral feed tables (ADDONS.md 6.3): sources an addon fetches, follows per user and library, entries, and the
// per-user state of an entry keyed by source kind and external id.

internal sealed class FeedSourceConfiguration : IEntityTypeConfiguration<FeedSource>
{
    public void Configure(EntityTypeBuilder<FeedSource> builder)
    {
        builder.ToTable("FeedSource");
        builder.Property(s => s.AddonId).HasMaxLength(FeedSource.MaxAddonIdLength);
        builder.Property(s => s.ExternalId).HasMaxLength(FeedSource.MaxExternalIdLength);
        builder.Property(s => s.Title).HasMaxLength(FeedSource.MaxTitleLength);
        builder.Property(s => s.ThumbnailUrl).HasMaxLength(FeedSource.MaxThumbnailUrlLength);
        builder.Property(s => s.FetchState).HasMaxLength(FeedSource.MaxFetchStateLength);
        builder.HasIndex(s => new { s.AddonId, s.ExternalId }).IsUnique();
    }
}

internal sealed class FeedFollowConfiguration : IEntityTypeConfiguration<FeedFollow>
{
    public void Configure(EntityTypeBuilder<FeedFollow> builder)
    {
        builder.ToTable("FeedFollow");
        builder.HasOne<User>().WithMany().HasForeignKey(f => f.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Library>().WithMany().HasForeignKey(f => f.LibraryId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FeedSource>().WithMany().HasForeignKey(f => f.FeedSourceId).OnDelete(DeleteBehavior.NoAction);
        builder.HasIndex(f => new { f.UserId, f.LibraryId, f.FeedSourceId }).IsUnique();
    }
}

internal sealed class FeedEntryConfiguration : IEntityTypeConfiguration<FeedEntry>
{
    public void Configure(EntityTypeBuilder<FeedEntry> builder)
    {
        builder.ToTable("FeedEntry");
        builder.Property(e => e.ExternalId).HasMaxLength(FeedEntry.MaxExternalIdLength);
        builder.Property(e => e.Title).HasMaxLength(FeedEntry.MaxTitleLength);
        builder.Property(e => e.ThumbnailUrl).HasMaxLength(FeedEntry.MaxThumbnailUrlLength);
        builder.HasOne<FeedSource>().WithMany().HasForeignKey(e => e.FeedSourceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(e => new { e.FeedSourceId, e.ExternalId }).IsUnique();
        builder.HasIndex(e => new { e.FeedSourceId, e.PublishedAt });
    }
}

internal sealed class FeedEntryStateConfiguration : IEntityTypeConfiguration<FeedEntryState>
{
    public void Configure(EntityTypeBuilder<FeedEntryState> builder)
    {
        builder.ToTable("FeedEntryState");
        builder.Property(s => s.SourceKind).HasMaxLength(FeedEntryState.MaxSourceKindLength);
        builder.Property(s => s.ExternalId).HasMaxLength(FeedEntryState.MaxExternalIdLength);
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(s => new { s.UserId, s.SourceKind, s.ExternalId }).IsUnique();
        builder.HasIndex(s => s.UpdatedAt);
    }
}
