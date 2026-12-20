using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;

namespace Snugshelf.Data.Configurations;

// Auth-Tabellen (M0 T10, DATA_MODEL „Benutzerbezogen“ und „Betrieb, Auth“). Enums als Text (keine Datenbank-Enums).
// FKs laut D57 und der Löschtabelle in ARCHITECTURE §7: Device und RefreshToken CASCADE, Audit und Einladender SET NULL.

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("User");
        builder.Property(u => u.Name).HasMaxLength(User.MaxNameLength);
        builder.Property(u => u.NameKey).HasMaxLength(User.MaxNameLength * 4);
        builder.HasIndex(u => u.NameKey).IsUnique();
        builder.Property(u => u.Email).HasMaxLength(320);
        builder.Property(u => u.PasswordHash).HasMaxLength(512);
        builder.Property(u => u.Role).HasConversion<string>().HasMaxLength(16);
        builder.Property(u => u.Locale).HasMaxLength(16);
        builder.Property(u => u.UnratedPolicy).HasConversion<string>().HasMaxLength(16);
        builder.Property(u => u.PlaybackPrefs).HasMaxLength(2000);
        // No max length: up to 200 keys of 200 characters (D150, D168) exceed any useful fixed bound.
        builder.Property(u => u.SidebarOrder);
        // No max length: the server views code bounds the section list it accepts.
        builder.Property(u => u.Sections);
        builder.Property(u => u.HomeCarouselLibraryIds).HasGuidListConversion(2000);
        builder.Property(u => u.AvatarFile).HasMaxLength(User.MaxAvatarFileLength);
        // No max length: switched-off addon kinds of up to 200 characters each (D168 (10)).
        builder.Property(u => u.NotificationPrefs);
        // Systemuser deleted (D37, M0 T11): kommt mit der Migration, damit es ihn in jeder DB genau einmal gibt.
        builder.HasData(new User
        {
            Id = SystemUsers.DeletedId,
            Name = SystemUsers.DeletedName,
            NameKey = SystemUsers.DeletedNameKey,
            PasswordHash = string.Empty,
            Role = UserRole.User,
            IsSystem = true,
            CreatedAt = SystemUsers.SeededAt,
            AccessChangedAt = SystemUsers.SeededAt,
        });
    }
}

internal sealed class DeviceConfiguration : IEntityTypeConfiguration<Device>
{
    public void Configure(EntityTypeBuilder<Device> builder)
    {
        builder.ToTable("Device");
        builder.Property(d => d.Name).HasMaxLength(Device.MaxNameLength);
        builder.Property(d => d.Platform).HasMaxLength(Device.MaxPlatformLength);
        builder.Property(d => d.AppVersion).HasMaxLength(Device.MaxAppVersionLength);
        builder.HasOne<User>().WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> builder)
    {
        builder.ToTable("RefreshToken");
        builder.Property(t => t.Hash).HasMaxLength(64);
        // Die beiden heißen Pfade (DATA_MODEL „Indexe“): Refresh über den Hash, Widerruf der Familie (D29).
        builder.HasIndex(t => t.Hash).IsUnique();
        builder.HasIndex(t => t.FamilyId);
        builder.HasOne<Device>().WithMany().HasForeignKey(t => t.DeviceId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ApiKeyConfiguration : IEntityTypeConfiguration<ApiKey>
{
    public void Configure(EntityTypeBuilder<ApiKey> builder)
    {
        builder.ToTable("ApiKey");
        builder.Property(k => k.Name).HasMaxLength(ApiKey.MaxNameLength);
        builder.Property(k => k.Hash).HasMaxLength(ApiKey.HashLength);
        builder.HasIndex(k => k.Hash).IsUnique();
        builder.HasIndex(k => k.DeviceId).IsUnique();
        builder.HasIndex(k => k.UserId);
        builder.HasOne<User>().WithMany().HasForeignKey(k => k.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Device>().WithMany().HasForeignKey(k => k.DeviceId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class DeviceCodeConfiguration : IEntityTypeConfiguration<DeviceCode>
{
    public void Configure(EntityTypeBuilder<DeviceCode> builder)
    {
        builder.ToTable("DeviceCode");
        builder.Property(c => c.DeviceCodeHash).HasMaxLength(DeviceCode.HashLength);
        builder.HasIndex(c => c.DeviceCodeHash).IsUnique();
        builder.Property(c => c.UserCodeHash).HasMaxLength(DeviceCode.HashLength);
        builder.HasIndex(c => c.UserCodeHash);
        builder.Property(c => c.DeviceName).HasMaxLength(Device.MaxNameLength);
        builder.Property(c => c.Platform).HasMaxLength(Device.MaxPlatformLength);
        builder.Property(c => c.AppVersion).HasMaxLength(Device.MaxAppVersionLength);
        builder.Property(c => c.RequestIp).HasMaxLength(DeviceCode.MaxRequestIpLength);
        builder.Property(c => c.RequestPartition).HasMaxLength(DeviceCode.MaxRequestPartitionLength);
        builder.HasIndex(c => c.RequestPartition);
        builder.HasIndex(c => c.ExpiresAt);
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.ApprovedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Device>().WithMany().HasForeignKey(c => c.DeviceId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class SecurityAuditConfiguration : IEntityTypeConfiguration<SecurityAudit>
{
    // Room for addon audit kinds "<addonId>:<name>" (ADDONS.md 3, addon ids up to 100 characters).
    internal const int MaxKindLength = SecurityAuditKind.MaxLength;

    public void Configure(EntityTypeBuilder<SecurityAudit> builder)
    {
        builder.ToTable("SecurityAudit");
        builder.Property(a => a.Kind).HasConversion(k => k.Value, s => SecurityAuditKind.From(s)).HasMaxLength(MaxKindLength);
        builder.Property(a => a.Ip).HasMaxLength(64);
        builder.Property(a => a.Detail).HasMaxLength(8000);
        // Aufbewahrung und IP-Kürzung (housekeeping) laufen über At, Auskunft und Export über UserId.
        builder.HasIndex(a => a.At);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.ActorId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class InvitationConfiguration : IEntityTypeConfiguration<Invitation>
{
    public void Configure(EntityTypeBuilder<Invitation> builder)
    {
        builder.ToTable("Invitation");
        builder.Property(i => i.CodeHash).HasMaxLength(64);
        builder.HasIndex(i => i.CodeHash).IsUnique();
        builder.Property(i => i.Role).HasConversion<string>().HasMaxLength(16);
        builder.Property(i => i.LibraryIds).HasMaxLength(8000);
        builder.HasOne<User>().WithMany().HasForeignKey(i => i.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        builder.Property(i => i.PresetName).HasMaxLength(User.MaxNameLength);
        builder.Property(i => i.PresetAvatarFile).HasMaxLength(User.MaxAvatarFileLength);
        builder.Property(i => i.SourceAccountKey).HasMaxLength(200);
        builder.HasOne<ImportSource>().WithMany().HasForeignKey(i => i.ImportSourceId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class PasswordResetCodeConfiguration : IEntityTypeConfiguration<PasswordResetCode>
{
    public void Configure(EntityTypeBuilder<PasswordResetCode> builder)
    {
        builder.ToTable("PasswordResetCode");
        builder.Property(c => c.CodeHash).HasMaxLength(64);
        builder.HasIndex(c => c.CodeHash).IsUnique();
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
