using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Configurations;

internal sealed class ItemReviewConfiguration : IEntityTypeConfiguration<ItemReview>
{
    public void Configure(EntityTypeBuilder<ItemReview> builder)
    {
        builder.ToTable("ItemReview");
        builder.Property(r => r.Text).HasMaxLength(ItemReview.MaxTextLength);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Item>().WithMany().HasForeignKey(r => r.ItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(r => new { r.UserId, r.ItemId }).IsUnique();
        builder.HasIndex(r => new { r.ItemId, r.CreatedAt });
    }
}

internal sealed class RecommendationConfiguration : IEntityTypeConfiguration<Recommendation>
{
    internal const string OpenFilter = "\"DismissedAt\" IS NULL";

    public void Configure(EntityTypeBuilder<Recommendation> builder)
    {
        builder.ToTable("Recommendation");
        builder.Property(r => r.Kind).HasConversion<string>().HasMaxLength(10);
        builder.Property(r => r.CatalogueProvider).HasMaxLength(CatalogueId.MaxProviderLength);
        builder.Property(r => r.CatalogueKey).HasMaxLength(ExternalId.MaxValueLength);
        builder.Property(r => r.Note).HasMaxLength(Recommendation.MaxNoteLength);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.FromUserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.ToUserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(r => new { r.FromUserId, r.ToUserId, r.Kind, r.CatalogueProvider, r.CatalogueKey }, "IX_Recommendation_OpenPerTitle").IsUnique().HasFilter(OpenFilter);
        builder.HasIndex(r => new { r.ToUserId, r.DismissedAt });
    }
}

internal sealed class UserNotificationConfiguration : IEntityTypeConfiguration<UserNotification>
{
    public void Configure(EntityTypeBuilder<UserNotification> builder)
    {
        builder.ToTable("UserNotification");
        builder.Property(n => n.Kind).HasMaxLength(UserNotification.MaxKindLength);
        builder.Property(n => n.DedupeKey).HasMaxLength(UserNotification.MaxDedupeKeyLength);
        builder.Property(n => n.TargetKind).HasConversion<string>().HasMaxLength(10);
        builder.Property(n => n.TargetCatalogueProvider).HasMaxLength(CatalogueId.MaxProviderLength);
        builder.Property(n => n.TargetCatalogueKey).HasMaxLength(ExternalId.MaxValueLength);
        builder.Property(n => n.PayloadJson).HasMaxLength(UserNotification.MaxPayloadLength);
        builder.HasOne<User>().WithMany().HasForeignKey(n => n.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(n => new { n.UserId, n.Kind, n.DedupeKey }).IsUnique();
        builder.HasIndex(n => new { n.UserId, n.CreatedAt });
        builder.HasIndex(n => n.TargetItemId);
        builder.HasIndex(n => n.TargetLibraryId);
        builder.HasIndex(n => new { n.TargetKind, n.TargetCatalogueProvider, n.TargetCatalogueKey });
    }
}

internal sealed class YouTubeAccountLinkConfiguration : IEntityTypeConfiguration<YouTubeAccountLink>
{
    public void Configure(EntityTypeBuilder<YouTubeAccountLink> builder)
    {
        builder.ToTable("YouTubeAccountLink");
        builder.Property(l => l.GoogleChannelId).HasMaxLength(YouTubeLimits.MaxChannelIdLength);
        builder.Property(l => l.Title).HasMaxLength(YouTubeLimits.MaxTitleLength);
        builder.Property(l => l.RefreshTokenEncrypted).HasMaxLength(YouTubeAccountLink.MaxEncryptedTokenLength);
        builder.Property(l => l.ClientIdAtLink).HasMaxLength(YouTubeAccountLink.MaxClientIdLength);
        builder.Property(l => l.State).HasMaxLength(YouTubeAccountLink.MaxStateLength);
        builder.Property(l => l.RelinkReason).HasMaxLength(YouTubeAccountLink.MaxReasonLength);
        builder.HasOne<User>().WithMany().HasForeignKey(l => l.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(l => l.UserId).IsUnique();
    }
}

internal sealed class YouTubeChannelMuteConfiguration : IEntityTypeConfiguration<YouTubeChannelMute>
{
    public void Configure(EntityTypeBuilder<YouTubeChannelMute> builder)
    {
        builder.ToTable("YouTubeChannelMute");
        builder.Property(m => m.ChannelId).HasMaxLength(YouTubeLimits.MaxChannelIdLength);
        builder.HasOne<User>().WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(m => new { m.UserId, m.ChannelId }).IsUnique();
    }
}

internal sealed class YouTubeSeenVideoConfiguration : IEntityTypeConfiguration<YouTubeSeenVideo>
{
    public void Configure(EntityTypeBuilder<YouTubeSeenVideo> builder)
    {
        builder.ToTable("YouTubeSeenVideo");
        builder.Property(v => v.VideoId).HasMaxLength(YouTubeLimits.MaxVideoIdLength);
        builder.Property(v => v.ChannelId).HasMaxLength(YouTubeLimits.MaxChannelIdLength);
        builder.HasOne<User>().WithMany().HasForeignKey(v => v.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(v => new { v.UserId, v.VideoId }).IsUnique();
        builder.HasIndex(v => v.SeenAt);
    }
}

internal sealed class YouTubeVideoStateConfiguration : IEntityTypeConfiguration<YouTubeVideoState>
{
    public void Configure(EntityTypeBuilder<YouTubeVideoState> builder)
    {
        builder.ToTable("YouTubeVideoState");
        builder.Property(s => s.VideoId).HasMaxLength(YouTubeLimits.MaxVideoIdLength);
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(s => new { s.UserId, s.VideoId }).IsUnique();
        builder.HasIndex(s => s.UpdatedAt);
    }
}

internal sealed class UserBlockConfiguration : IEntityTypeConfiguration<UserBlock>
{
    public void Configure(EntityTypeBuilder<UserBlock> builder)
    {
        builder.ToTable("UserBlock", t => t.HasCheckConstraint("CK_UserBlock_NotSelf", "\"BlockerUserId\" <> \"BlockedUserId\""));
        builder.HasOne<User>().WithMany().HasForeignKey(b => b.BlockerUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(b => b.BlockedUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(b => new { b.BlockerUserId, b.BlockedUserId }, "IX_UserBlock_Pair").IsUnique();
        builder.HasIndex(b => b.BlockedUserId);
    }
}
