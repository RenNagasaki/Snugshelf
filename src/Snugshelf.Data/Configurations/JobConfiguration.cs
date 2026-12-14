using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;

namespace Snugshelf.Data.Configurations;

internal sealed class JobConfiguration : IEntityTypeConfiguration<Job>
{
    /// <summary>
    /// Filter des partiellen Unique-Index (DATA_MODEL „Job“): je Ziel höchstens ein aktiver Job der Arten aus
    /// <see cref="JobKinds.OnePerTarget"/> und höchstens ein wartender aus <see cref="JobKinds.MergeWhileQueued"/>.
    /// Bezeichner in doppelten Anführungszeichen verstehen Postgres und SQLite gleich. Die Sicherung dahinter ist der
    /// Scheduler, der unter einem Lock erst nach dem vorhandenen Job sucht.
    /// </summary>
    internal const string ActivePerTargetFilter =
        "(\"State\" IN ('Queued', 'WaitingForApproval', 'Running') AND \"Kind\" IN ('cleanup-run', 'item-purge', 'library-delete')) OR (\"State\" = 'Queued' AND \"Kind\" = 'scan')";

    public void Configure(EntityTypeBuilder<Job> builder)
    {
        builder.ToTable("Job");
        builder.Property(j => j.Kind).HasMaxLength(JobKinds.MaxLength);
        builder.Property(j => j.State).HasConversion<string>().HasMaxLength(32);
        builder.Property(j => j.TargetType).HasMaxLength(32);
        builder.Property(j => j.Parameters).HasMaxLength(100_000);
        builder.Property(j => j.Error).HasMaxLength(Job.MaxErrorLength);
        builder.Property(j => j.Result).HasMaxLength(Job.MaxResultLength);
        builder.HasIndex(j => new { j.State, j.CreatedAt });
        builder.HasIndex(j => new { j.Kind, j.TargetType, j.TargetId }).IsUnique().HasFilter(ActivePerTargetFilter)
            .HasDatabaseName("IX_Job_ActivePerTarget");
        builder.HasIndex(j => new { j.TargetType, j.TargetId });
    }
}
