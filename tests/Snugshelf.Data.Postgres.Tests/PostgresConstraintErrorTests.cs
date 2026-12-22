using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Snugshelf.Data.Postgres.Tests;

/// <summary><see cref="PostgresProvider.IsForeignKeyViolation"/> (D172): only SQLSTATE 23503, also as an inner exception.</summary>
public class PostgresConstraintErrorTests
{
    private static readonly PostgresProvider Provider = new("Host=unused");

    private static PostgresException Error(string sqlState) => new("violation", "ERROR", "ERROR", sqlState);

    [Fact]
    public void A_foreign_key_violation_is_recognized() =>
        Assert.True(Provider.IsForeignKeyViolation(Error(PostgresErrorCodes.ForeignKeyViolation)));

    [Fact]
    public void A_foreign_key_violation_inside_a_DbUpdateException_is_recognized() =>
        Assert.True(Provider.IsForeignKeyViolation(new DbUpdateException("save failed", Error("23503"))));

    [Theory]
    [InlineData("23505")]
    [InlineData("23502")]
    public void Other_constraint_violations_are_not_foreign_key_violations(string sqlState) =>
        Assert.False(Provider.IsForeignKeyViolation(new DbUpdateException("save failed", Error(sqlState))));

    [Fact]
    public void An_unrelated_exception_without_inner_exception_is_not_a_foreign_key_violation() =>
        Assert.False(Provider.IsForeignKeyViolation(new InvalidOperationException("other")));

    [Fact]
    public void Null_is_refused() =>
        Assert.Throws<ArgumentNullException>(() => Provider.IsForeignKeyViolation(null!));
}
