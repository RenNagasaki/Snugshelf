using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Configurations;

internal sealed class AddonStateConfiguration : IEntityTypeConfiguration<AddonState>
{
    internal const string LowercaseIdCheck = "CK_AddonState_LowercaseId";

    public void Configure(EntityTypeBuilder<AddonState> builder)
    {
        builder.ToTable("AddonState", t => t.HasCheckConstraint(LowercaseIdCheck, "\"AddonId\" = lower(\"AddonId\")"));
        builder.Property(a => a.AddonId).HasMaxLength(AddonState.MaxAddonIdLength);
        builder.Property(a => a.InstalledVersion).HasMaxLength(AddonState.MaxVersionLength);
        builder.Property(a => a.PendingVersion).HasMaxLength(AddonState.MaxVersionLength);
        builder.Property(a => a.Status)
            .HasConversion(s => AddonStatusNames.ToName(s), s => AddonStatusNames.FromName(s))
            .HasMaxLength(AddonStatusNames.MaxLength);
        builder.Property(a => a.Reason).HasMaxLength(AddonState.MaxReasonLength);
        builder.Property(a => a.TrustedPublisherKey).HasMaxLength(AddonState.MaxPublisherKeyLength);
        builder.Property(a => a.Names).HasMaxLength(AddonState.MaxNamesLength);
        builder.Property(a => a.Publisher).HasMaxLength(AddonState.MaxPublisherLength);
        builder.Property(a => a.License).HasMaxLength(AddonState.MaxLicenseLength);
        builder.HasIndex(a => a.AddonId, "IX_AddonState_AddonId").IsUnique();
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.InstalledByUserId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class AddonDataConfiguration : IEntityTypeConfiguration<AddonData>
{
    internal const string ScopeIdsCheck = "CK_AddonData_ScopeIds";

    public void Configure(EntityTypeBuilder<AddonData> builder)
    {
        builder.ToTable("AddonData", t => t.HasCheckConstraint(ScopeIdsCheck, ScopeIdsSql()));
        builder.Property(d => d.AddonId).HasMaxLength(AddonState.MaxAddonIdLength);
        builder.Property(d => d.Scope)
            .HasConversion(s => AddonDataScopeNames.ToName(s), s => AddonDataScopeNames.FromName(s))
            .HasMaxLength(AddonDataScopeNames.MaxLength);
        builder.Property(d => d.Key).HasMaxLength(AddonData.MaxKeyLength);
        // CASCADE so an addon store write racing a purge or merge never fails the job (D160); the participants still
        // delete and re-point explicitly.
        builder.HasOne<Item>().WithMany().HasForeignKey(d => d.ItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Library>().WithMany().HasForeignKey(d => d.LibraryId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(d => new { d.AddonId, d.Key }, "IX_AddonData_Global").IsUnique().HasFilter(ScopeFilter(AddonDataScope.Global));
        builder.HasIndex(d => new { d.AddonId, d.LibraryId, d.Key }, "IX_AddonData_Library").IsUnique().HasFilter(ScopeFilter(AddonDataScope.Library));
        builder.HasIndex(d => new { d.AddonId, d.ItemId, d.Key }, "IX_AddonData_Item").IsUnique().HasFilter(ScopeFilter(AddonDataScope.Item));
        builder.HasIndex(d => new { d.AddonId, d.UserId, d.Key }, "IX_AddonData_User").IsUnique().HasFilter(ScopeFilter(AddonDataScope.User));
        builder.HasIndex(d => new { d.AddonId, d.UserId, d.ItemId, d.Key }, "IX_AddonData_UserItem").IsUnique().HasFilter(ScopeFilter(AddonDataScope.UserItem));
        builder.HasIndex(d => d.ItemId);
        builder.HasIndex(d => d.LibraryId);
        builder.HasIndex(d => d.UserId);
    }

    internal static string ScopeFilter(AddonDataScope scope) => $"\"Scope\" = '{AddonDataScopeNames.ToName(scope)}'";

    private static string ScopeIdsSql()
    {
        static string IdCheck(string column, bool required) => $"\"{column}\" IS {(required ? "NOT " : "")}NULL";

        static string Ids(AddonDataScope scope)
        {
            var (library, item, user) = AddonData.RequiredIds(scope);
            return $"{IdCheck("LibraryId", library)} AND {IdCheck("ItemId", item)} AND {IdCheck("UserId", user)}";
        }

        return string.Join(" OR ", Enum.GetValues<AddonDataScope>().Select(s => $"({ScopeFilter(s)} AND {Ids(s)})"));
    }
}

internal sealed class ClientCatalogueConfiguration : IEntityTypeConfiguration<ClientCatalogue>
{
    public void Configure(EntityTypeBuilder<ClientCatalogue> builder)
    {
        builder.ToTable("ClientCatalogue");
        builder.Property(c => c.Hash).HasMaxLength(ClientCatalogue.HashLength);
        builder.HasIndex(c => c.Hash, "IX_ClientCatalogue_Hash").IsUnique();
        builder.HasIndex(c => c.LastUsedAt);
    }
}
