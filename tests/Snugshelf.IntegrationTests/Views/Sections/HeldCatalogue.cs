using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Views.Engine;

namespace Snugshelf.IntegrationTests.Views.Sections;

/// <summary>
/// The catalogue provider of the title 603 on a fake clock: details (one trailer, one image) and similar titles, both
/// held until <see cref="Release"/>, with a count of the calls and of the budgets started against the clock.
/// </summary>
internal sealed class HeldCatalogue
{
    private const string Details = "/3/movie/603";
    private const string Similar = "/3/movie/603/recommendations";

    private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim _reached = new(0);
    private int _detailsCalls;
    private int _similarCalls;

    public HeldCatalogue(params int[] similar)
    {
        var results = string.Join(",", similar.Select(id => $$"""{"id": {{id}}, "media_type": "movie", "title": "Similar"}"""));
        Web = new FakeWeb()
            .JsonFor(Details, "append_to_response=images", """
                {"adult": false, "id": 603, "title": "Arrival", "original_language": "en", "vote_average": 7.9, "vote_count": 18000,
                 "images": {"backdrops": [{"file_path": "/b1.jpg", "iso_639_1": null, "width": 3840, "height": 2160}], "posters": []},
                 "videos": {"results": [
                   {"iso_639_1": "en", "name": "Official Trailer", "key": "tFMo3UJ4B4g", "site": "YouTube", "type": "Trailer", "official": true, "published_at": "2016-01-01T00:00:00.000Z"}]}}
                """)
            .Json(Similar, $$"""{"results": [{{results}}]}""");
        Web.OnRequest = async request =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case Details:
                    Interlocked.Increment(ref _detailsCalls);
                    break;
                case Similar:
                    Interlocked.Increment(ref _similarCalls);
                    break;
                default:
                    return;
            }
            _reached.Release();
            await _gate.Task;
        };
    }

    public FakeWeb Web { get; }

    public BudgetClock Clock { get; } = new();

    /// <summary>The provider calls so far: title details, similar titles.</summary>
    public (int Details, int Similar) Calls => (Volatile.Read(ref _detailsCalls), Volatile.Read(ref _similarCalls));

    public void Use(IServiceCollection services)
    {
        FakeProviders.Use(services, Web);
        services.AddSingleton<TimeProvider>(Clock);
    }

    /// <summary>Waits until the provider holds both calls of a page.</summary>
    public async Task HeldAsync(CancellationToken cancellationToken)
    {
        for (var i = 0; i < 2; i++)
            Assert.True(await _reached.WaitAsync(ItemHost.Wait, cancellationToken), "The provider was not called.");
    }

    public void Release() => _gate.TrySetResult();

    /// <summary>A clock that stands still and tells when a request has started its catalogue budget.</summary>
    internal sealed class BudgetClock() : FakeTimeProvider(ViewScene.Start)
    {
        public static readonly TimeSpan Budget = TimeSpan.FromSeconds(3);

        private readonly SemaphoreSlim _started = new(0);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            if (dueTime == Budget)
                _started.Release();
            return timer;
        }

        /// <summary>Waits until one more page waits for the title details and the similar titles.</summary>
        public async Task PageWaitsAsync(CancellationToken cancellationToken)
        {
            for (var i = 0; i < 2; i++)
                Assert.True(await _started.WaitAsync(ItemHost.Wait, cancellationToken), "The page started no budget.");
        }
    }
}
