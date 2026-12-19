using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Configurations;

internal sealed class PlaylistConfiguration : IEntityTypeConfiguration<Playlist>
{
    public void Configure(EntityTypeBuilder<Playlist> builder)
    {
        builder.ToTable("Playlist");
        builder.Property(p => p.Name).HasMaxLength(Playlist.MaxNameLength);
        builder.HasOne<User>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(p => p.UserId);
        builder.Property(p => p.ImportKey).HasMaxLength(Playlist.MaxImportKeyLength);
        builder.HasIndex(p => new { p.UserId, p.ImportKey }).IsUnique().HasFilter("\"ImportKey\" IS NOT NULL");
    }
}

internal sealed class PlaylistEntryConfiguration : IEntityTypeConfiguration<PlaylistEntry>
{
    public void Configure(EntityTypeBuilder<PlaylistEntry> builder)
    {
        builder.ToTable("PlaylistEntry");
        builder.HasOne<Playlist>().WithMany().HasForeignKey(e => e.PlaylistId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Item>().WithMany().HasForeignKey(e => e.ItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(e => new { e.PlaylistId, e.Position });
        builder.HasIndex(e => new { e.PlaylistId, e.ItemId }).IsUnique();
        builder.HasIndex(e => e.ItemId);
    }
}

internal sealed class WatchlistWishConfiguration : IEntityTypeConfiguration<WatchlistWish>
{
    public void Configure(EntityTypeBuilder<WatchlistWish> builder)
    {
        builder.ToTable("WatchlistWish");
        builder.Property(w => w.Kind).HasConversion<string>().HasMaxLength(10);
        builder.Property(w => w.CatalogueProvider).HasMaxLength(CatalogueId.MaxProviderLength);
        builder.Property(w => w.CatalogueKey).HasMaxLength(ExternalId.MaxValueLength);
        builder.Property(w => w.Title).HasMaxLength(WatchlistWish.MaxTitleLength);
        builder.Property(w => w.PosterPath).HasMaxLength(Person.MaxProfilePathLength);
        builder.HasOne<User>().WithMany().HasForeignKey(w => w.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(w => new { w.UserId, w.Kind, w.CatalogueProvider, w.CatalogueKey }).IsUnique();
        builder.HasIndex(w => new { w.Kind, w.CatalogueProvider, w.CatalogueKey });
    }
}
