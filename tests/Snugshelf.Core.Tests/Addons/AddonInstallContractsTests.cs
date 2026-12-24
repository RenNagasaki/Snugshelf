using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Security;

namespace Snugshelf.Core.Tests.Addons;

/// <summary>Statuses, job kinds and audit kinds of addon installation (plan <c>m8-addon-install</c>, WP 4, 11, 13, 15).</summary>
public sealed class AddonInstallContractsTests
{
    [Theory]
    [InlineData(AddonStatus.Loaded, "loaded")]
    [InlineData(AddonStatus.Failed, "failed")]
    [InlineData(AddonStatus.Disabled, "disabled")]
    [InlineData(AddonStatus.Missing, "missing")]
    [InlineData(AddonStatus.Installed, "installed")]
    [InlineData(AddonStatus.AwaitingConfirmation, "awaiting-confirmation")]
    public void Status_names_round_trip(AddonStatus status, string name)
    {
        Assert.Equal(name, AddonStatusNames.ToName(status));
        Assert.Equal(status, AddonStatusNames.FromName(name));
    }

    [Fact]
    public void Every_status_name_fits_the_column()
    {
        var longest = Enum.GetValues<AddonStatus>().Max(s => AddonStatusNames.ToName(s).Length);

        Assert.Equal(21, longest);
        Assert.True(longest <= AddonStatusNames.MaxLength);
    }

    [Fact]
    public void An_unknown_status_name_is_refused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => AddonStatusNames.FromName("awaiting_confirmation"));

    [Fact]
    public void The_update_check_runs_exclusive_and_a_second_request_merges_into_the_queued_job()
    {
        Assert.Contains(JobKinds.AddonUpdateCheck, JobKinds.All);
        Assert.Contains(JobKinds.AddonUpdateCheck, JobKinds.RunExclusive);
        Assert.DoesNotContain(JobKinds.AddonUpdateCheck, JobKinds.OnePerTarget);
        Assert.DoesNotContain(JobKinds.AddonUpdateCheck, JobKinds.StartableByAdmin);
        Assert.Equal("{}", JobKinds.MergeWhileQueued[JobKinds.AddonUpdateCheck]("{}", "{}"));
        Assert.Equal("addon-update-check", JobKinds.AddonUpdateCheck);
    }

    [Fact]
    public void Data_deletion_is_one_job_per_addon_row()
    {
        Assert.Equal(("addon-delete-data", "Addon"), (JobKinds.AddonDeleteData, JobTargetTypes.Addon));
        Assert.Contains(JobKinds.AddonDeleteData, JobKinds.All);
        Assert.Contains(JobKinds.AddonDeleteData, JobKinds.OnePerTarget);
        Assert.DoesNotContain(JobKinds.AddonDeleteData, JobKinds.RunExclusive);
        Assert.False(JobKinds.MergeWhileQueued.ContainsKey(JobKinds.AddonDeleteData));
        Assert.DoesNotContain(JobKinds.AddonDeleteData, JobKinds.StartableByAdmin);
    }

    [Theory]
    [InlineData("AddonInstalled")]
    [InlineData("AddonUpdated")]
    [InlineData("AddonRemoved")]
    [InlineData("AddonDataDeleted")]
    [InlineData("AddonPublisherTrusted")]
    [InlineData("AddonPublisherUntrusted")]
    [InlineData("AddonRepositoryAdded")]
    [InlineData("AddonRepositoryRemoved")]
    [InlineData("AddonUnsignedConfirmed")]
    public void The_install_audit_kinds_are_core_kinds(string name)
    {
        Assert.Contains(name, SecurityAuditKind.CoreKindNames);
        Assert.Equal(name, SecurityAuditKind.From(name).Value);
    }
}
