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
        builder.HasData(new ServerSettings { Id = ServerSettings.SingletonId, MetadataLanguage = MetadataLanguages.Default, Version = 0 });
    }
}
