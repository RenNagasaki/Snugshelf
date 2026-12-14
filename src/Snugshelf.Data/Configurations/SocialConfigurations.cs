using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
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
        builder.Property(r => r.TmdbId).HasMaxLength(ExternalId.MaxValueLength);
        builder.Property(r => r.Note).HasMaxLength(Recommendation.MaxNoteLength);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.FromUserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.ToUserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(r => new { r.FromUserId, r.ToUserId, r.Kind, r.TmdbId }, "IX_Recommendation_OpenPerTitle").IsUnique().HasFilter(OpenFilter);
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
        builder.Property(n => n.TargetTmdbId).HasMaxLength(ExternalId.MaxValueLength);
        builder.Property(n => n.PayloadJson).HasMaxLength(UserNotification.MaxPayloadLength);
        builder.HasOne<User>().WithMany().HasForeignKey(n => n.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(n => new { n.UserId, n.Kind, n.DedupeKey }).IsUnique();
        builder.HasIndex(n => new { n.UserId, n.CreatedAt });
        builder.HasIndex(n => n.TargetItemId);
        builder.HasIndex(n => n.TargetLibraryId);
        builder.HasIndex(n => new { n.TargetKind, n.TargetTmdbId });
    }
}

internal sealed class YouTubeChannelConfiguration : IEntityTypeConfiguration<YouTubeChannel>
{
    public void Configure(EntityTypeBuilder<YouTubeChannel> builder)
    {
        builder.ToTable("YouTubeChannel");
        builder.Property(c => c.ChannelId).HasMaxLength(YouTubeChannel.MaxChannelIdLength);
        builder.Property(c => c.Title).HasMaxLength(YouTubeChannel.MaxTitleLength);
        builder.Property(c => c.ThumbUrl).HasMaxLength(YouTubeChannel.MaxUrlLength);
        builder.Property(c => c.FeedETag).HasMaxLength(YouTubeChannel.MaxETagLength);
        builder.Property(c => c.FeedLastModified).HasMaxLength(YouTubeChannel.MaxETagLength);
        builder.HasIndex(c => c.ChannelId).IsUnique();
    }
}

internal sealed class YouTubeFollowConfiguration : IEntityTypeConfiguration<YouTubeFollow>
{
    public void Configure(EntityTypeBuilder<YouTubeFollow> builder)
    {
        builder.ToTable("YouTubeFollow");
        builder.HasOne<User>().WithMany().HasForeignKey(f => f.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Library>().WithMany().HasForeignKey(f => f.LibraryId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<YouTubeChannel>().WithMany().HasForeignKey(f => f.YouTubeChannelId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(f => new { f.UserId, f.LibraryId, f.YouTubeChannelId }).IsUnique();
        builder.HasIndex(f => f.LibraryId);
        builder.HasIndex(f => f.YouTubeChannelId);
    }
}

internal sealed class YouTubeVideoConfiguration : IEntityTypeConfiguration<YouTubeVideo>
{
    public void Configure(EntityTypeBuilder<YouTubeVideo> builder)
    {
        builder.ToTable("YouTubeVideo");
        builder.Property(v => v.VideoId).HasMaxLength(YouTubeVideo.MaxVideoIdLength);
        builder.Property(v => v.Title).HasMaxLength(YouTubeChannel.MaxTitleLength);
        builder.Property(v => v.ThumbUrl).HasMaxLength(YouTubeChannel.MaxUrlLength);
        builder.HasOne<YouTubeChannel>().WithMany().HasForeignKey(v => v.YouTubeChannelId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(v => v.VideoId).IsUnique();
        builder.HasIndex(v => new { v.YouTubeChannelId, v.PublishedAt });
        builder.HasIndex(v => v.FetchedAt);
    }
}

internal sealed class YouTubeVideoStateConfiguration : IEntityTypeConfiguration<YouTubeVideoState>
{
    public void Configure(EntityTypeBuilder<YouTubeVideoState> builder)
    {
        builder.ToTable("YouTubeVideoState");
        builder.Property(s => s.VideoId).HasMaxLength(YouTubeVideo.MaxVideoIdLength);
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(s => new { s.UserId, s.VideoId }).IsUnique();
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
