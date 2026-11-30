using HsClassifier.API.Controllers;
using HsClassifier.Domain.Classification;
using HsClassifier.Infrastructure.Services;
using Microsoft.Extensions.Configuration;

namespace HsClassifier.Tests;

public class GuestAccessTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 2, 3, 0, 0, TimeSpan.Zero); // 10:00 WIB

    private static GuestQuotaService Quota(ManualClock clock, string? limit = null) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(
            limit is null ? [] : new Dictionary<string, string?> { ["Quota:GuestDailyClassifications"] = limit }).Build(), clock);

    [Fact]
    public void Default_limit_is_5_per_guest_and_the_blocked_try_is_not_counted()
    {
        var q = Quota(new ManualClock(T0));
        for (var i = 1; i <= 5; i++) Assert.Equal(i, q.TryConsume("a").Used);
        var blocked = q.TryConsume("a");
        Assert.False(blocked.Allowed);
        Assert.Equal(5, blocked.Used);
        Assert.True(q.TryConsume("b").Allowed);
    }

    [Fact]
    public void New_wib_day_resets_the_count()
    {
        var clock = new ManualClock(T0);
        var q = Quota(clock, "1");
        Assert.True(q.TryConsume("a").Allowed);
        Assert.False(q.TryConsume("a").Allowed);
        clock.Advance(TimeSpan.FromHours(15)); // 01:00 WIB next day
        Assert.True(q.TryConsume("a").Allowed);
    }

    [Fact]
    public void A_guest_can_only_continue_its_own_case()
    {
        var q = Quota(new ManualClock(T0));
        q.Own(42, "a");
        Assert.True(q.Owns(42, "a"));
        Assert.False(q.Owns(42, "b"));
        Assert.False(q.Owns(43, "a"));
    }

    [Fact]
    public void Determined_result_shows_only_the_4_digit_heading()
    {
        var g = GuestClassificationController.ToGuest(new ClassificationSessionResult
            { CaseId = 1, Status = "DETERMINED", FinalCode = "8429.51.10", FinalDescription = "x", ConfidenceScore = 90 });
        Assert.Equal("8429", g.Heading);
        Assert.Null(g.Message);
    }

    [Fact]
    public void Clarification_inside_one_heading_is_answered_with_that_heading()
    {
        var g = GuestClassificationController.ToGuest(new ClassificationSessionResult
        {
            Status = "NEED_CLARIFICATION", CandidateCodes = ["8429.51.10", "8429.52.00"],
            Questions = [new ClassificationQuestion { FactType = "f", QuestionText = "?" }],
        });
        Assert.Equal("DETERMINED", g.Status);
        Assert.Equal("8429", g.Heading);
        Assert.Null(g.Questions);
    }

    [Fact]
    public void Clarification_across_headings_keeps_questions_but_drops_full_codes()
    {
        var q = new ClassificationQuestion { FactType = "f", QuestionText = "?" };
        q.Impact.EliminatedCodes.Add("8429.51.10");
        var g = GuestClassificationController.ToGuest(new ClassificationSessionResult
            { Status = "NEED_CLARIFICATION", CandidateCodes = ["8429.51.10", "8430.10.00"], Questions = [q] });
        Assert.Equal(["8429", "8430"], g.CandidateHeadings);
        Assert.Empty(g.Questions![0].Impact.EliminatedCodes);
    }

    [Fact]
    public void Expert_review_result_has_no_code()
    {
        var g = GuestClassificationController.ToGuest(new ClassificationSessionResult
            { Status = "NEED_EXPERT_REVIEW", FinalCode = "8429.51.10", CandidateCodes = ["8429.51.10"] });
        Assert.Null(g.Heading);
        Assert.Null(g.CandidateHeadings);
    }
}
