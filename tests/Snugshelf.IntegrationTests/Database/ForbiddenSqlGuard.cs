using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Snugshelf.IntegrationTests.Database;

/// <summary>
/// Wächter aus Spike a: lehnt SQL ab, das auf nicht-deterministischen Collations scheitert (PostgreSQL 18: ILIKE,
/// SIMILAR TO und POSIX-Regex). Jeder Kontext aus <see cref="TestDatabase"/> trägt ihn, für beide Provider.
/// </summary>
public sealed class ForbiddenSqlGuard : DbCommandInterceptor
{
    private static readonly (string Token, string Reason)[] Forbidden =
    [
        (" ILIKE ", "ILIKE"),
        (" SIMILAR TO ", "SIMILAR TO"),
        (" ~ ", "~ (Regex)"),
        (" ~* ", "~* (Regex)"),
        (" !~ ", "!~ (Regex)"),
        (" !~* ", "!~* (Regex)"),
    ];

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Check(command.CommandText);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Check(command.CommandText);
        return ValueTask.FromResult(result);
    }

    private static void Check(string sql)
    {
        foreach (var (token, reason) in Forbidden)
        {
            if (sql.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Verbotene Übersetzung {reason} auf nicht-deterministischer Collation:\n{sql}");
            }
        }
    }
}
