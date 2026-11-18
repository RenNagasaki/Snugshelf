using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Snugshelf.IntegrationTests.Postgres;

/// <summary>
/// Spike a (M0 T1, DATABASE.md): Wie übersetzt Npgsql die String-Methoden, und laufen sie auf einer
/// nicht-deterministischen ICU-Collation (Groß-/Kleinschreibung egal)? Ergebnis steht in DATABASE.md.
/// Dazu der Entwurf des Wächters, der verbotene Übersetzungen findet (<see cref="ForbiddenSqlGuard"/>).
/// </summary>
public sealed class CollationTranslationTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Collation = "snugshelf_ci";

    public async ValueTask InitializeAsync()
    {
        await using var context = CreateContext();
        await context.Database.EnsureCreatedAsync();
        if (!await context.Titles.AnyAsync())
        {
            context.Titles.AddRange(
                new Title { Name = "The Matrix", Fragment = "MATRIX" },
                new Title { Name = "Alien", Fragment = "alien" },
                new Title { Name = "Blade Runner", Fragment = "RUNNER" });
            await context.SaveChangesAsync();
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private TitleContext CreateContext(ForbiddenSqlGuard? guard = null)
    {
        var builder = new DbContextOptionsBuilder<TitleContext>().UseNpgsql(postgres.ConnectionString);
        if (guard is not null)
        {
            builder.AddInterceptors(guard);
        }

        return new TitleContext(builder.Options);
    }

    [Fact]
    public async Task Constant_patterns_become_like_and_ignore_case()
    {
        await using var context = CreateContext(new ForbiddenSqlGuard());
        var ct = TestContext.Current.CancellationToken;

        var contains = context.Titles.Where(t => t.Name.Contains("matrix"));
        var startsWith = context.Titles.Where(t => t.Name.StartsWith("the"));
        var endsWith = context.Titles.Where(t => t.Name.EndsWith("RUNNER"));

        Assert.Contains("LIKE '%matrix%'", contains.ToQueryString(), StringComparison.Ordinal);
        Assert.Contains("LIKE 'the%'", startsWith.ToQueryString(), StringComparison.Ordinal);
        Assert.Contains("LIKE '%RUNNER'", endsWith.ToQueryString(), StringComparison.Ordinal);

        Assert.Equal("The Matrix", (await contains.SingleAsync(ct)).Name);
        Assert.Equal("The Matrix", (await startsWith.SingleAsync(ct)).Name);
        Assert.Equal("Blade Runner", (await endsWith.SingleAsync(ct)).Name);
    }

    [Fact]
    public async Task Parameter_patterns_become_like_and_ignore_case()
    {
        await using var context = CreateContext(new ForbiddenSqlGuard());
        var ct = TestContext.Current.CancellationToken;
        var term = "LIEN";

        var query = context.Titles.Where(t => t.Name.Contains(term));

        Assert.Contains("LIKE @term_contains", query.ToQueryString(), StringComparison.Ordinal);
        Assert.Equal("Alien", (await query.SingleAsync(ct)).Name);
    }

    [Fact]
    public async Task Column_patterns_become_strpos_left_right_and_ignore_case()
    {
        await using var context = CreateContext(new ForbiddenSqlGuard());
        var ct = TestContext.Current.CancellationToken;

        var contains = context.Titles.Where(t => t.Name.Contains(t.Fragment));
        var startsWith = context.Titles.Where(t => t.Name.StartsWith(t.Fragment));
        var endsWith = context.Titles.Where(t => t.Name.EndsWith(t.Fragment));

        Assert.Contains("strpos(", contains.ToQueryString(), StringComparison.Ordinal);
        Assert.Contains("left(", startsWith.ToQueryString(), StringComparison.Ordinal);
        Assert.Contains("right(", endsWith.ToQueryString(), StringComparison.Ordinal);

        Assert.Equal(3, await contains.CountAsync(ct));
        Assert.Equal("Alien", (await startsWith.SingleAsync(ct)).Name);
        Assert.Equal(3, await endsWith.CountAsync(ct));
    }

    [Fact]
    public async Task IndexOf_becomes_strpos_and_ignores_case()
    {
        await using var context = CreateContext(new ForbiddenSqlGuard());
        var ct = TestContext.Current.CancellationToken;

        var query = context.Titles.Where(t => t.Name.IndexOf("MATRIX") == 4);

        Assert.Contains("strpos(", query.ToQueryString(), StringComparison.Ordinal);
        Assert.Equal("The Matrix", (await query.SingleAsync(ct)).Name);
    }

    [Fact]
    public async Task ILike_fails_on_a_nondeterministic_collation()
    {
        await using var context = CreateContext();
        var ct = TestContext.Current.CancellationToken;

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => context.Titles.Where(t => EF.Functions.ILike(t.Name, "%matrix%")).ToListAsync(ct));

        // 0A000 feature_not_supported: "nondeterministic collations are not supported for ILIKE"
        Assert.Equal(PostgresErrorCodes.FeatureNotSupported, error.SqlState);
    }

    [Fact]
    public async Task Guard_rejects_forbidden_translations_before_they_reach_the_server()
    {
        await using var context = CreateContext(new ForbiddenSqlGuard());
        var ct = TestContext.Current.CancellationToken;

        var ilike = await Assert.ThrowsAsync<InvalidOperationException>(
            () => context.Titles.Where(t => EF.Functions.ILike(t.Name, "%x%")).ToListAsync(ct));
        var regex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => context.Titles.Where(t => System.Text.RegularExpressions.Regex.IsMatch(t.Name, "^A")).ToListAsync(ct));

        Assert.Contains("ILIKE", ilike.Message, StringComparison.Ordinal);
        Assert.Contains("~", regex.Message, StringComparison.Ordinal);
    }

    public sealed class Title
    {
        public int Id { get; set; }

        public required string Name { get; set; }

        public required string Fragment { get; set; }
    }

    public sealed class TitleContext(DbContextOptions<TitleContext> options) : DbContext(options)
    {
        public DbSet<Title> Titles => Set<Title>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            // Wie DATABASE.md: ICU, Stärke 2 (Groß-/Kleinschreibung egal, Akzente zählen), nicht-deterministisch.
            modelBuilder.HasCollation(Collation, locale: "und-u-ks-level2", provider: "icu", deterministic: false);
            modelBuilder.Entity<Title>(e =>
            {
                e.ToTable("spike_titles");
                e.Property(t => t.Name).UseCollation(Collation);
                e.Property(t => t.Fragment).UseCollation(Collation);
            });
        }
    }
}

/// <summary>
/// Entwurf (Spike a): lehnt SQL ab, das auf nicht-deterministischen Collations scheitert
/// (PostgreSQL 18: ILIKE, SIMILAR TO und POSIX-Regex). Wird in T6 Teil der Test-Fixture beider Provider.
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
