using Microsoft.EntityFrameworkCore;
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
        builder.Property(s => s.FeaturedLibraryIds).HasGuidListConversion(8000);
        builder.Property(s => s.YouTubeOAuthClientId).HasMaxLength(ServerSettings.MaxYouTubeClientIdLength);
        builder.Property(s => s.YouTubeOAuthClientSecretEncrypted).HasMaxLength(ServerSettings.MaxEncryptedSecretLength);
        builder.Property(s => s.YouTubeApiKeyEncrypted).HasMaxLength(ServerSettings.MaxEncryptedSecretLength);
        builder.Property(s => s.PlexClientIdentifier).HasMaxLength(ServerSettings.MaxPlexClientIdentifierLength);
        builder.Property(s => s.AdminContact).HasMaxLength(ServerSettings.MaxAdminContactLength);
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
