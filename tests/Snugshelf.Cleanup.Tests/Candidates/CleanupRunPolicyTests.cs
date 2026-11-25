using Snugshelf.Cleanup.Runs;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Cleanup;

namespace Snugshelf.Cleanup.Tests.Candidates;

/// <summary>Reine Regeln der Läufe (Plan <c>m4-candidates</c>): Limits (Review H-5) und Wiederholen gescheiterter Kandidaten (R-M3, R-N7).</summary>
public sealed class CleanupRunPolicyTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private static CleanupRule Rule(int? items, long? bytes) =>
        new() { Name = "r", NameKey = "r", MaxItemsPerRun = items, MaxBytesPerRun = bytes };

    [Theory]
    [InlineData(null, null, 1000, long.MaxValue, false)]
    [InlineData(0, 0L, 1000, long.MaxValue, false)]
    [InlineData(2, null, 2, 0L, false)]
    [InlineData(2, null, 3, 0L, true)]
    [InlineData(null, 1000L, 50, 1000L, false)]
    [InlineData(null, 1000L, 1, 1001L, true)]
    [InlineData(5, 1000L, 6, 10L, true)]
    public void Limits_hold_back_only_above_the_bound_and_empty_or_zero_is_unlimited(int? maxItems, long? maxBytes, int count, long bytes, bool exceeds) =>
        Assert.Equal(exceeds, CleanupRunLimits.Exceeds(Rule(maxItems, maxBytes), count, bytes));

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(4, 8)]
    public void The_backoff_doubles_from_one_hour(int attempts, int hours) =>
        Assert.Equal(T0.AddHours(hours), CleanupRetryPolicy.NextAttempt(CleanupErrors.ArrUnavailable, attempts, T0));

    [Fact]
    public void After_the_fifth_attempt_there_is_no_next_one() =>
        Assert.Null(CleanupRetryPolicy.NextAttempt(CleanupErrors.ArrUnavailable, CleanupRetryPolicy.MaxAttempts, T0));

    [Theory]
    [InlineData(CleanupErrors.ArrMismatch)]
    [InlineData(CleanupErrors.PathOutside)]
    [InlineData(CleanupErrors.Exdev)]
    [InlineData(CleanupErrors.ActionUnavailable)]
    [InlineData(CleanupErrors.SourceUnreachable)]
    public void Final_codes_are_never_retried(string code)
    {
        Assert.False(CleanupRetryPolicy.IsRetryable(code));
        Assert.Null(CleanupRetryPolicy.NextAttempt(code, 1, T0));
    }
}
