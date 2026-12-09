using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;

namespace Snugshelf.Data.Configurations;

internal sealed class ServerSettingsConfiguration : IEntityTypeConfiguration<ServerSettings>
{
    public void Configure(EntityTypeBuilder<ServerSettings> builder)
    {
        builder.ToTable("ServerSettings");
        builder.Property(s => s.MetadataLanguage).HasMaxLength(MetadataLanguages.MaxLength);
        builder.Property(s => s.LiveTvCreators).HasConversion<string>().HasMaxLength(16);
        builder.Property(s => s.LiveTvDefaultPlayback).HasConversion<string>().HasMaxLength(16);
        builder.Property(s => s.FeaturedLibraryIds).HasMaxLength(8000).HasConversion(
            ids => string.Join(',', ids),
            text => text.Length == 0 ? new List<Guid>() : text.Split(',', StringSplitOptions.None).Select(Guid.Parse).ToList(),
            new ValueComparer<List<Guid>>((a, b) => a!.SequenceEqual(b!), ids => ids.Aggregate(0, (hash, id) => HashCode.Combine(hash, id)), ids => ids.ToList()));
        builder.HasData(new ServerSettings
        {
            Id = ServerSettings.SingletonId,
            MetadataLanguage = MetadataLanguages.Default,
            BackdropEnabled = true,
            AmbientBackdropEnabled = true,
            ThemeMusicEnabled = true,
            ThemeVolume = 50,
            ThemeDownload = false,
            FeaturedLibraryIds = [],
            LiveTvCreators = LiveTvCreators.Admins,
            LiveTvDefaultPlayback = LiveTvPlayback.ClientStitching,
            TrailerEmbedEnabled = true,
            Version = 0,
        });
    }
}
