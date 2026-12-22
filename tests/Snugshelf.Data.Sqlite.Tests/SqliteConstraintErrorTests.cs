using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Snugshelf.Data.Sqlite.Tests;

/// <summary><see cref="SqliteProvider.IsForeignKeyViolation"/> (D172): only the extended code 787, also as an inner exception.</summary>
public class SqliteConstraintErrorTests
{
    private const int Constraint = 19;

    private static readonly SqliteProvider Provider = new("unused.db");

    private static SqliteException Error(int extendedCode) => new("violation", Constraint, extendedCode);

    [Fact]
    public void A_foreign_key_violation_is_recognized() =>
        Assert.True(Provider.IsForeignKeyViolation(Error(787)));

    [Fact]
    public void A_foreign_key_violation_inside_a_DbUpdateException_is_recognized() =>
        Assert.True(Provider.IsForeignKeyViolation(new DbUpdateException("save failed", Error(787))));

    [Theory]
    [InlineData(2067)]
    [InlineData(1299)]
    public void Other_constraint_violations_are_not_foreign_key_violations(int extendedCode) =>
        Assert.False(Provider.IsForeignKeyViolation(new DbUpdateException("save failed", Error(extendedCode))));

    [Fact]
    public void An_unrelated_exception_without_inner_exception_is_not_a_foreign_key_violation() =>
        Assert.False(Provider.IsForeignKeyViolation(new InvalidOperationException("other")));

    [Fact]
    public void Null_is_refused() =>
        Assert.Throws<ArgumentNullException>(() => Provider.IsForeignKeyViolation(null!));
}
