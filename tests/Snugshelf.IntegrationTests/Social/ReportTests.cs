using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Social;

/// <summary>
/// Reports of reviews and recommendation notes (VIEWS.md 8.2): one admin notice per entry with reporter and content,
/// counted up on a repeat, own content refused, unseen content not found, rate-limit policy <c>report</c>. Both providers.
/// </summary>
public sealed class ReportTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<HttpResponseMessage> ReportReviewAsync(ItemHost host, Guid reviewId, Guid user) =>
        host.SendAsync(HttpMethod.Post, $"/reviews/{reviewId}/report", userId: user);

    private static Task<HttpResponseMessage> ReportRecommendationAsync(ItemHost host, Guid recommendationId, Guid user) =>
        host.SendAsync(HttpMethod.Post, $"/recommendations/{recommendationId}/report", userId: user);

    private static async Task<List<AdminNotice>> NoticesAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        return await db.AdminNotices.AsNoTracking().Where(n => n.Code == "content.reported").OrderBy(n => n.Scope).ToListAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_foreign_review_raises_one_notice_with_reporter_and_cut_text_and_a_repeat_counts_it_up(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var heat = await SocialSeed.MovieAsync(host, library.Id, "Heat", "949");
        var anna = await BrowseSeed.UserAsync(host, library.Id);
        var ben = await BrowseSeed.UserAsync(host, library.Id);
        var outsider = await host.AddUserAsync();
        var text = new string('a', 500) + "TAIL" + new string('b', 96);
        var review = await SocialSeed.ReviewAsync(host, heat.Id, anna, text);

        var own = await ReportReviewAsync(host, review.Id, anna);
        var unseen = await ReportReviewAsync(host, review.Id, outsider);
        var unknown = await ReportReviewAsync(host, Guid.NewGuid(), ben);
        Assert.Equal((HttpStatusCode.BadRequest, "social.report_own"), (own.StatusCode, await ItemHost.CodeAsync(own)));
        Assert.Equal((HttpStatusCode.NotFound, "review.not_found"), (unseen.StatusCode, await ItemHost.CodeAsync(unseen)));
        Assert.Equal((HttpStatusCode.NotFound, "review.not_found"), (unknown.StatusCode, await ItemHost.CodeAsync(unknown)));
        Assert.Empty(await NoticesAsync(host));

        Assert.Equal(HttpStatusCode.NoContent, (await ReportReviewAsync(host, review.Id, ben)).StatusCode);
        var first = Assert.Single(await NoticesAsync(host));
        Assert.Equal((AdminNoticeSeverity.Warning, $"review:{review.Id:D}", 1), (first.Severity, first.Scope, first.Count));
        Assert.Contains($"{await SocialSeed.NameAsync(host, ben)} ({ben:D})", first.Message, StringComparison.Ordinal);
        Assert.Contains($"{await SocialSeed.NameAsync(host, anna)} ({anna:D})", first.Message, StringComparison.Ordinal);
        Assert.EndsWith(": " + new string('a', 500), first.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("TAIL", first.Message, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.NoContent, (await ReportReviewAsync(host, review.Id, ben)).StatusCode);
        Assert.Equal(2, Assert.Single(await NoticesAsync(host)).Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_recommendation_note_is_reported_by_its_recipient_only(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var heat = await SocialSeed.MovieAsync(host, library.Id, "Heat", "949");
        var sender = await BrowseSeed.UserAsync(host, library.Id);
        var reader = await BrowseSeed.UserAsync(host, library.Id);
        var other = await BrowseSeed.UserAsync(host, library.Id);
        var recommendation = await SocialSeed.RecommendAsync(host, sender, heat.Id, reader, "Rude note.");

        var own = await ReportRecommendationAsync(host, recommendation, sender);
        var foreign = await ReportRecommendationAsync(host, recommendation, other);
        Assert.Equal((HttpStatusCode.BadRequest, "social.report_own"), (own.StatusCode, await ItemHost.CodeAsync(own)));
        Assert.Equal((HttpStatusCode.NotFound, "recommendation.not_found"), (foreign.StatusCode, await ItemHost.CodeAsync(foreign)));

        Assert.Equal(HttpStatusCode.NoContent, (await ReportRecommendationAsync(host, recommendation, reader)).StatusCode);
        var notice = Assert.Single(await NoticesAsync(host));
        Assert.Equal(($"recommendation:{recommendation:D}", 1), (notice.Scope, notice.Count));
        Assert.Contains($"{await SocialSeed.NameAsync(host, reader)} ({reader:D})", notice.Message, StringComparison.Ordinal);
        Assert.Contains($"{await SocialSeed.NameAsync(host, sender)} ({sender:D})", notice.Message, StringComparison.Ordinal);
        Assert.EndsWith(": Rude note.", notice.Message, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Post, $"/recommendations/{recommendation}/dismiss", userId: reader)).StatusCode);
        var dismissed = await ReportRecommendationAsync(host, recommendation, reader);
        Assert.Equal((HttpStatusCode.NotFound, "recommendation.not_found"), (dismissed.StatusCode, await ItemHost.CodeAsync(dismissed)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_eleventh_report_of_a_user_within_the_hour_is_refused_for_both_kinds(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var heat = await SocialSeed.MovieAsync(host, library.Id, "Heat", "949");
        var anna = await BrowseSeed.UserAsync(host, library.Id);
        var ben = await BrowseSeed.UserAsync(host, library.Id);
        var carl = await BrowseSeed.UserAsync(host, library.Id);
        var review = await SocialSeed.ReviewAsync(host, heat.Id, anna, "Fine.");
        var recommendation = await SocialSeed.RecommendAsync(host, anna, heat.Id, ben, "Look.");

        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.NoContent, (await ReportReviewAsync(host, review.Id, ben)).StatusCode);
        var eleventh = await ReportReviewAsync(host, review.Id, ben);
        var otherKind = await ReportRecommendationAsync(host, recommendation, ben);

        Assert.Equal((HttpStatusCode.TooManyRequests, "request.rate_limited"), (eleventh.StatusCode, await ItemHost.CodeAsync(eleventh)));
        Assert.Equal(HttpStatusCode.TooManyRequests, otherKind.StatusCode);
        Assert.Equal(10, Assert.Single(await NoticesAsync(host)).Count);
        Assert.Equal(HttpStatusCode.NoContent, (await ReportReviewAsync(host, review.Id, carl)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Get, $"/items/{heat.Id}/reviews", userId: ben)).StatusCode);
    }
}
