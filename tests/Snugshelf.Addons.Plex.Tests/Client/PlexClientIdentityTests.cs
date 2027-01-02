using System.Text.Json;

namespace Snugshelf.Addons.Plex.Tests;

public sealed class PlexClientIdentityTests
{
    private const string StoreKey = "client-identifier";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonElement Text(string value) => JsonSerializer.SerializeToElement(value);

    [Fact]
    public async Task The_first_use_stores_a_new_identifier_as_text_under_its_key()
    {
        var store = new FakeStore();

        var identifier = await new PlexClientIdentity(store).GetAsync(Ct);

        Assert.Matches("^snugshelf-[0-9a-f]{32}$", identifier);
        Assert.Equal(identifier, store[StoreKey]!.Value.GetString());
        Assert.Equal(identifier, await new PlexClientIdentity(store).GetAsync(Ct));
        Assert.Equal(1, store.Writes);
    }

    [Fact]
    public async Task A_stored_identifier_is_used_on_and_read_once()
    {
        var store = new FakeStore().With(StoreKey, Text("snugshelf-of-the-previous-image"));
        var identity = new PlexClientIdentity(store);

        Assert.Equal("snugshelf-of-the-previous-image", await identity.GetAsync(Ct));
        Assert.Equal("snugshelf-of-the-previous-image", await identity.GetAsync(Ct));

        Assert.Equal((1, 0), (store.Reads, store.Writes));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Two_first_uses_at_once_end_with_the_same_identifier(bool sameInstance)
    {
        var bothRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readers = 0;
        var store = new FakeStore();
        store.AfterRead = () =>
        {
            if (Interlocked.Increment(ref readers) == 2)
                bothRead.SetResult();
            return bothRead.Task;
        };
        var first = new PlexClientIdentity(store);
        var second = sameInstance ? first : new PlexClientIdentity(store);

        var identifiers = await Task.WhenAll(first.GetAsync(Ct), second.GetAsync(Ct));

        Assert.Equal(identifiers[0], identifiers[1]);
        Assert.Equal(identifiers[0], store[StoreKey]!.Value.GetString());
        Assert.Equal(1, store.Writes);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("{\"id\":1}")]
    public async Task A_stored_value_that_is_no_identifier_is_replaced(string json)
    {
        var store = new FakeStore().With(StoreKey, JsonSerializer.Deserialize<JsonElement>(json));

        var identifier = await new PlexClientIdentity(store).GetAsync(Ct);

        Assert.Matches("^snugshelf-[0-9a-f]{32}$", identifier);
        Assert.Equal(identifier, store[StoreKey]!.Value.GetString());
    }

    [Fact]
    public async Task An_identifier_that_cannot_be_stored_is_never_handed_out()
    {
        var store = new FakeStore { Full = true };

        await Assert.ThrowsAsync<InvalidOperationException>(() => new PlexClientIdentity(store).GetAsync(Ct));
    }
}
