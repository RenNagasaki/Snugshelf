using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Configurations;

internal sealed class AdminNoticeConfiguration : IEntityTypeConfiguration<AdminNotice>
{
    public void Configure(EntityTypeBuilder<AdminNotice> builder)
    {
        builder.ToTable("AdminNotice");
        // Keine Datenbank-Enums (DATABASE.md): als Text, damit neue Werte keine Migration brauchen.
        builder.Property(n => n.Severity).HasConversion<string>().HasMaxLength(16);
        builder.Property(n => n.Code).HasMaxLength(100);
        builder.Property(n => n.Scope).HasMaxLength(200);
        builder.Property(n => n.Message).HasMaxLength(4000);
        // Dedupe-Schlüssel. Scope ist nie null (leer = Server), sonst wären zwei globale Hinweise im Index verschieden.
        builder.HasIndex(n => new { n.Code, n.Scope }).IsUnique();
    }
}
