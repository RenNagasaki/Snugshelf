using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Snugshelf.Core.Appearance;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Configurations;

internal sealed class AppearanceConfiguration : IEntityTypeConfiguration<Appearance>
{
    public void Configure(EntityTypeBuilder<Appearance> builder)
    {
        builder.ToTable("Appearance");
        builder.Property(a => a.Accent).HasMaxLength(32);
        builder.Property(a => a.Mode).HasMaxLength(32);
        builder.Property(a => a.Corners).HasMaxLength(32);
        builder.Property(a => a.Headings).HasMaxLength(32);
        builder.Property(a => a.ServerName).HasMaxLength(AppearanceValues.ServerNameMaxLength);
        builder.Property(a => a.LogoFile).HasMaxLength(User.MaxAvatarFileLength);
        builder.HasData(new Appearance
        {
            Id = Appearance.SingletonId,
            Accent = AppearanceValues.DefaultAccent,
            Mode = AppearanceValues.DefaultMode,
            Corners = AppearanceValues.DefaultCorners,
            Headings = AppearanceValues.DefaultHeadings,
            HomeHero = true,
            Version = 0,
        });
    }
}
