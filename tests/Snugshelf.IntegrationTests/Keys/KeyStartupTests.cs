using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Keys;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Timers;

namespace Snugshelf.IntegrationTests.Keys;

/// <summary>Schlüssel im echten Host (M0 T8): angelegt beim ersten Start, behalten beim Neustart, Abbruch bei unlesbarer Datei.</summary>
public sealed class KeyStartupTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string KeyDirectory(TestDatabase db) => Path.Combine(db.Root, "config", "keys");

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Restart_keeps_signing_and_pseudonym_keys(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        SigningKey token, media;
        string pseudonym;
        await using (var first = await db.StartHostAsync(Ct))
        {
            Assert.True(first.ExitCode == ExitCodes.Ok, first.Messages);
            var keys = first.Services.GetRequiredService<ISigningKeys>();
            token = keys.Current(SigningKeyPurpose.AccessToken);
            media = keys.Current(SigningKeyPurpose.MediaUrl);
            pseudonym = first.Services.GetRequiredService<IPseudonymizer>().Pseudonymize(PseudonymPurpose.Audit, Guid.Empty);
            Assert.Contains(first.Services.GetServices<IScheduledTimer>(), t => t.Name == KeyRotationTimer.TimerName);
        }

        Assert.NotEmpty(Directory.EnumerateFiles(KeyDirectory(db), "key-*.xml"));
        await using var second = await db.StartHostAsync(Ct);

        Assert.True(second.ExitCode == ExitCodes.Ok, second.Messages);
        var restarted = second.Services.GetRequiredService<ISigningKeys>();
        Assert.Equal(token.Kid, restarted.Current(SigningKeyPurpose.AccessToken).Kid);
        Assert.True(token.Material.Span.SequenceEqual(restarted.Current(SigningKeyPurpose.AccessToken).Material.Span));
        Assert.Equal(media.Kid, restarted.Current(SigningKeyPurpose.MediaUrl).Kid);
        Assert.Equal(pseudonym, second.Services.GetRequiredService<IPseudonymizer>().Pseudonymize(PseudonymPurpose.Audit, Guid.Empty));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unreadable_key_file_aborts_the_start_with_exit_code_74(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await using (var first = await db.StartHostAsync(Ct))
            Assert.True(first.ExitCode == ExitCodes.Ok, first.Messages);
        var signing = Path.Combine(KeyDirectory(db), KeyFiles.Signing);
        await File.WriteAllTextAsync(signing, "not protected", Ct);

        await using var second = await db.StartHostAsync(Ct);

        Assert.Equal(ExitCodes.KeysUnusable, second.ExitCode);
        Assert.Contains(KeyFiles.Signing, second.Messages, StringComparison.Ordinal);
        Assert.Equal("not protected", await File.ReadAllTextAsync(signing, Ct));
    }
}
