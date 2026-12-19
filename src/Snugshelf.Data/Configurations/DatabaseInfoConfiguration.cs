using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Configurations;

internal sealed class DatabaseInfoConfiguration : IEntityTypeConfiguration<DatabaseInfo>
{
    public void Configure(EntityTypeBuilder<DatabaseInfo> builder)
    {
        builder.ToTable("DatabaseInfo");
        builder.Property(i => i.Provider).HasMaxLength(16);
    }
}
