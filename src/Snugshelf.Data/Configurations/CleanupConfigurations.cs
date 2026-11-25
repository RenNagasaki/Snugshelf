using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Configurations;

// Lösch-Regeln (M4 Welle 0a, DATA_MODEL, D105, D106). FKs auf Item und User RESTRICT: Zeilen räumen nur die Teilnehmer
// der harten Löschung und des Zusammenführens und der Löschschritt ab (Data/Cleanup). Partielle Filter mit Bezeichnern
// in doppelten Anführungszeichen verstehen Postgres und SQLite gleich.

internal static class CleanupFilters
{
    internal const string ActiveCandidate = "\"State\" IN ('Pending', 'Executing')";
    internal const string ActiveItemCandidate = "\"MediaVersionId\" IS NULL AND " + ActiveCandidate;
    internal const string ActiveVersionCandidate = "\"MediaVersionId\" IS NOT NULL AND " + ActiveCandidate;
    internal const string PausedRun = "\"State\" = 'Paused'";

    // bool als Wahrheitswert: Postgres boolean, SQLite INTEGER 0/1 (Provider-Test in CleanupDataTests).
    internal const string Locked = "\"Locked\"";
    internal const string NotLocked = "NOT \"Locked\"";
}

internal sealed class CleanupRuleConfiguration : IEntityTypeConfiguration<CleanupRule>
{
    public void Configure(EntityTypeBuilder<CleanupRule> builder)
    {
        builder.ToTable("CleanupRule");
        builder.Property(r => r.Name).HasMaxLength(CleanupRule.MaxNameLength);
        builder.Property(r => r.NameKey).HasMaxLength(CleanupRule.MaxNameLength * 4);
        builder.HasIndex(r => r.NameKey).IsUnique();
        builder.Property(r => r.DryRunReason).HasMaxLength(64);
        builder.Property(r => r.UserSet).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.Scope).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.Action).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.Conditions).HasMaxLength(CleanupRule.MaxConditionsLength);
        builder.Property(r => r.Schedule).HasMaxLength(CleanupRule.MaxScheduleLength);
    }
}

internal sealed class CleanupRuleLibraryConfiguration : IEntityTypeConfiguration<CleanupRuleLibrary>
{
    public void Configure(EntityTypeBuilder<CleanupRuleLibrary> builder)
    {
        builder.ToTable("CleanupRuleLibrary");
        builder.HasKey(l => new { l.RuleId, l.LibraryId });
        builder.HasOne<CleanupRule>().WithMany().HasForeignKey(l => l.RuleId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Library>().WithMany().HasForeignKey(l => l.LibraryId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(l => l.LibraryId);
    }
}

internal sealed class CleanupRuleUserConfiguration : IEntityTypeConfiguration<CleanupRuleUser>
{
    public void Configure(EntityTypeBuilder<CleanupRuleUser> builder)
    {
        builder.ToTable("CleanupRuleUser");
        builder.HasKey(u => new { u.RuleId, u.UserId });
        builder.Property(u => u.Mode).HasConversion<string>().HasMaxLength(16);
        builder.HasOne<CleanupRule>().WithMany().HasForeignKey(u => u.RuleId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(u => u.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(u => u.UserId);
    }
}

internal sealed class CleanupRunConfiguration : IEntityTypeConfiguration<CleanupRun>
{
    public void Configure(EntityTypeBuilder<CleanupRun> builder)
    {
        builder.ToTable("CleanupRun");
        builder.Property(r => r.Trigger).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.State).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.PausedReason).HasConversion<string>().HasMaxLength(16);
        builder.HasOne<CleanupRule>().WithMany().HasForeignKey(r => r.RuleId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Job>().WithMany().HasForeignKey(r => r.JobId).OnDelete(DeleteBehavior.SetNull);
        // Höchstens ein angehaltener Lauf je Regel (D105 (1), D106 (1)).
        builder.HasIndex(r => r.RuleId, "IX_CleanupRun_PausedPerRule").IsUnique().HasFilter(CleanupFilters.PausedRun);
        builder.HasIndex(r => new { r.RuleId, r.StartedAt }, "IX_CleanupRun_RuleId_StartedAt");
        builder.HasIndex(r => new { r.State, r.FinishedAt });
        builder.HasIndex(r => r.JobId);
    }
}

internal sealed class CleanupRunItemConfiguration : IEntityTypeConfiguration<CleanupRunItem>
{
    public void Configure(EntityTypeBuilder<CleanupRunItem> builder)
    {
        builder.ToTable("CleanupRunItem");
        builder.HasKey(i => new { i.RunId, i.ItemId });
        builder.Property(i => i.Title).HasMaxLength(CleanupRunItem.MaxTitleLength);
        builder.Property(i => i.Action).HasConversion<string>().HasMaxLength(16);
        builder.HasOne<CleanupRun>().WithMany().HasForeignKey(i => i.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class CleanupCandidateConfiguration : IEntityTypeConfiguration<CleanupCandidate>
{
    public void Configure(EntityTypeBuilder<CleanupCandidate> builder)
    {
        builder.ToTable("CleanupCandidate");
        builder.Property(c => c.State).HasConversion<string>().HasMaxLength(16);
        builder.Property(c => c.ReleasedReason).HasMaxLength(32);
        builder.Property(c => c.Action).HasConversion<string>().HasMaxLength(16);
        builder.Property(c => c.Step).HasConversion<string>().HasMaxLength(16);
        builder.Property(c => c.FilesDeleted).HasMaxLength(CleanupCandidate.MaxFilesDeletedLength);
        builder.Property(c => c.LastError).HasMaxLength(Job.MaxErrorLength);
        builder.HasOne<Item>().WithMany().HasForeignKey(c => c.ItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<MediaVersion>().WithMany().HasForeignKey(c => c.MediaVersionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Library>().WithMany().HasForeignKey(c => c.LibraryId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<CleanupRun>().WithMany().HasForeignKey(c => c.RunId).OnDelete(DeleteBehavior.SetNull);
        // Ein aktiver Kandidat je Item bzw. je Version (DELETION_RULES „Ein Kandidat pro Item“, B-4). Ebenen regelt der Code (D106 (4)).
        builder.HasIndex(c => c.ItemId, "IX_CleanupCandidate_ActivePerItem").IsUnique().HasFilter(CleanupFilters.ActiveItemCandidate);
        builder.HasIndex(c => c.MediaVersionId, "IX_CleanupCandidate_ActivePerVersion").IsUnique().HasFilter(CleanupFilters.ActiveVersionCandidate);
        builder.HasIndex(c => new { c.State, c.DeleteAt });
        builder.HasIndex(c => new { c.LibraryId, c.State });
        builder.HasIndex(c => c.RunId);
        builder.HasIndex(c => c.ItemId, "IX_CleanupCandidate_ItemId");
        builder.HasIndex(c => c.MediaVersionId, "IX_CleanupCandidate_MediaVersionId");
    }
}

internal sealed class CleanupCandidateRuleConfiguration : IEntityTypeConfiguration<CleanupCandidateRule>
{
    public void Configure(EntityTypeBuilder<CleanupCandidateRule> builder)
    {
        builder.ToTable("CleanupCandidateRule");
        builder.HasKey(r => new { r.CandidateId, r.RuleId });
        builder.HasOne<CleanupCandidate>().WithMany().HasForeignKey(r => r.CandidateId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<CleanupRule>().WithMany().HasForeignKey(r => r.RuleId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(r => r.RuleId);
    }
}

internal sealed class CleanupAuditEntryConfiguration : IEntityTypeConfiguration<CleanupAuditEntry>
{
    public void Configure(EntityTypeBuilder<CleanupAuditEntry> builder)
    {
        builder.ToTable("CleanupAuditEntry");
        builder.Property(a => a.Action).HasConversion<string>().HasMaxLength(32);
        builder.Property(a => a.Detail).HasMaxLength(CleanupAuditEntry.MaxDetailLength);
        builder.HasOne<CleanupCandidate>().WithMany().HasForeignKey(a => a.CandidateId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<CleanupRun>().WithMany().HasForeignKey(a => a.RunId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.ActorId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(a => a.At);
        builder.HasIndex(a => a.CandidateId);
        builder.HasIndex(a => a.RunId);
        builder.HasIndex(a => a.ActorId);
    }
}

internal sealed class KeepMarkConfiguration : IEntityTypeConfiguration<KeepMark>
{
    public void Configure(EntityTypeBuilder<KeepMark> builder)
    {
        builder.ToTable("KeepMark");
        builder.Property(k => k.Reason).HasMaxLength(KeepMark.MaxReasonLength);
        builder.HasOne<Item>().WithMany().HasForeignKey(k => k.ItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(k => k.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(k => new { k.ItemId, k.UserId }, "IX_KeepMark_PerUser").IsUnique().HasFilter(CleanupFilters.NotLocked);
        builder.HasIndex(k => k.ItemId, "IX_KeepMark_LockedPerItem").IsUnique().HasFilter(CleanupFilters.Locked);
        builder.HasIndex(k => k.UserId);
        builder.HasIndex(k => k.ExpiresAt);
    }
}

internal sealed class TrashEntryConfiguration : IEntityTypeConfiguration<TrashEntry>
{
    public void Configure(EntityTypeBuilder<TrashEntry> builder)
    {
        builder.ToTable("TrashEntry");
        builder.Property(t => t.Title).HasMaxLength(TrashEntry.MaxTitleLength);
        builder.Property(t => t.OriginalPath).HasMaxLength(TrashEntry.MaxPathLength);
        builder.Property(t => t.TrashPath).HasMaxLength(TrashEntry.MaxPathLength);
        builder.HasOne<LibraryFolder>().WithMany().HasForeignKey(t => t.LibraryFolderId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<CleanupCandidate>().WithMany().HasForeignKey(t => t.CandidateId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(t => t.LibraryFolderId);
        builder.HasIndex(t => new { t.PurgedAt, t.RestoredAt });
        builder.HasIndex(t => t.MediaFileId);
        builder.HasIndex(t => t.CandidateId);
    }
}

internal sealed class ArrUnmonitorPendingConfiguration : IEntityTypeConfiguration<ArrUnmonitorPending>
{
    public void Configure(EntityTypeBuilder<ArrUnmonitorPending> builder)
    {
        builder.ToTable("ArrUnmonitorPending");
        builder.Property(a => a.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(a => a.ArrIds).HasMaxLength(ArrUnmonitorPending.MaxArrIdsLength);
        builder.Property(a => a.LastError).HasMaxLength(Job.MaxErrorLength);
        builder.HasOne<ArrInstance>().WithMany().HasForeignKey(a => a.ArrInstanceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Library>().WithMany().HasForeignKey(a => a.LibraryId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<CleanupCandidate>().WithMany().HasForeignKey(a => a.CandidateId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(a => a.ArrInstanceId);
        builder.HasIndex(a => a.CandidateId);
        builder.HasIndex(a => a.LibraryId);
    }
}
