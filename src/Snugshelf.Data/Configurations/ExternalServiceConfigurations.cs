using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Configurations;

// Neutral service tables (ADDONS.md 6.3): an addon's service, its request targets, holdings and pending actions.
// Settings and payloads are the owning addon's JSON text, never queried by content.

internal sealed class ExternalServiceConfiguration : IEntityTypeConfiguration<ExternalService>
{
    public void Configure(EntityTypeBuilder<ExternalService> builder)
    {
        builder.ToTable("ExternalService");
        builder.Property(s => s.AddonId).HasMaxLength(ExternalService.MaxAddonIdLength);
        builder.Property(s => s.Kind).HasMaxLength(ExternalService.MaxKindLength);
        builder.Property(s => s.Name).HasMaxLength(ExternalService.MaxNameLength);
        builder.Property(s => s.BaseUrl).HasMaxLength(ExternalService.MaxBaseUrlLength);
        builder.Property(s => s.SecretEncrypted).HasMaxLength(ExternalService.MaxSecretLength);
        builder.Property(s => s.Settings).HasMaxLength(ExternalService.MaxSettingsLength);
        builder.Property(s => s.WebhookSecretHash).HasMaxLength(ExternalService.MaxWebhookSecretHashLength);
        builder.Property(s => s.Points).HasMaxLength(ExternalService.MaxPointsLength);
    }
}

internal sealed class ExternalServiceTargetConfiguration : IEntityTypeConfiguration<ExternalServiceTarget>
{
    internal const string DefaultFilter = "\"IsDefault\"";

    public void Configure(EntityTypeBuilder<ExternalServiceTarget> builder)
    {
        builder.ToTable("ExternalServiceTarget");
        builder.HasOne<ExternalService>().WithMany().HasForeignKey(t => t.ServiceId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(t => t.ContentKind).HasMaxLength(ExternalContentKinds.MaxLength);
        builder.Property(t => t.Name).HasMaxLength(ExternalServiceTarget.MaxNameLength);
        builder.Property(t => t.Quality).HasMaxLength(ExternalQuality.MaxLength);
        builder.Property(t => t.Settings).HasMaxLength(ExternalServiceTarget.MaxSettingsLength);
        builder.HasIndex(t => new { t.ServiceId, t.Name }).IsUnique();
        builder.HasIndex(t => new { t.ContentKind, t.Quality }, "IX_ExternalServiceTarget_DefaultPerKind").IsUnique().HasFilter(DefaultFilter);
    }
}

internal sealed class ExternalHoldingConfiguration : IEntityTypeConfiguration<ExternalHolding>
{
    public void Configure(EntityTypeBuilder<ExternalHolding> builder)
    {
        builder.ToTable("ExternalHolding");
        builder.Property(h => h.ExternalEntryKey).HasMaxLength(ExternalHolding.MaxEntryKeyLength);
        builder.Property(h => h.ContentKind).HasMaxLength(ExternalContentKinds.MaxLength);
        builder.Property(h => h.QualityKey).HasMaxLength(ExternalHolding.MaxQualityKeyLength);
        builder.Property(h => h.HeldSeasons).HasMaxLength(4000)
            .HasConversion(MediaRequestConfiguration.IntListConverter(), MediaRequestConfiguration.IntLists);
        builder.HasOne<ExternalService>().WithMany().HasForeignKey(h => h.ServiceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(h => new { h.ServiceId, h.ExternalEntryKey }).IsUnique();
    }
}

internal sealed class ExternalHoldingCatalogueIdConfiguration : IEntityTypeConfiguration<ExternalHoldingCatalogueId>
{
    public void Configure(EntityTypeBuilder<ExternalHoldingCatalogueId> builder)
    {
        builder.ToTable("ExternalHoldingCatalogueId");
        builder.HasKey(c => new { c.HoldingId, c.Provider });
        builder.Property(c => c.Provider).HasMaxLength(CatalogueId.MaxProviderLength);
        builder.Property(c => c.Key).HasMaxLength(ExternalId.MaxValueLength);
        builder.HasOne<ExternalHolding>().WithMany().HasForeignKey(c => c.HoldingId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(c => new { c.Provider, c.Key });
    }
}

internal sealed class ExternalPendingActionConfiguration : IEntityTypeConfiguration<ExternalPendingAction>
{
    public void Configure(EntityTypeBuilder<ExternalPendingAction> builder)
    {
        builder.ToTable("ExternalPendingAction");
        builder.Property(a => a.ActionKind).HasMaxLength(ExternalPendingAction.MaxActionKindLength);
        builder.Property(a => a.Payload).HasMaxLength(ExternalPendingAction.MaxPayloadLength);
        builder.Property(a => a.LastError).HasMaxLength(Job.MaxErrorLength);
        builder.HasOne<ExternalService>().WithMany().HasForeignKey(a => a.ServiceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Library>().WithMany().HasForeignKey(a => a.LibraryId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<CleanupCandidate>().WithMany().HasForeignKey(a => a.CandidateId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(a => a.ServiceId);
        builder.HasIndex(a => a.CandidateId);
        builder.HasIndex(a => a.LibraryId);
    }
}
