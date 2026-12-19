using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Configurations;

internal sealed class AdminNoticeConfiguration : IEntityTypeConfiguration<AdminNotice>
{
    // Room for addon notice codes "<addonId>.<code>" (addon ids up to 100 characters).
    internal const int MaxCodeLength = 200;

    public void Configure(EntityTypeBuilder<AdminNotice> builder)
    {
        builder.ToTable("AdminNotice");
        // Keine Datenbank-Enums (DATABASE.md): als Text, damit neue Werte keine Migration brauchen.
        builder.Property(n => n.Severity).HasConversion<string>().HasMaxLength(16);
        builder.Property(n => n.Code).HasMaxLength(MaxCodeLength);
        builder.Property(n => n.Scope).HasMaxLength(200);
        builder.Property(n => n.Message).HasMaxLength(4000);
        // Dedupe-Schlüssel. Scope ist nie null (leer = Server), sonst wären zwei globale Hinweise im Index verschieden.
        builder.HasIndex(n => new { n.Code, n.Scope }).IsUnique();
    }
}
