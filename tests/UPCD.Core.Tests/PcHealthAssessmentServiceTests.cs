using UPCD.App.Models;
using UPCD.App.Services;
using Xunit;

namespace UPCD.Core.Tests;

public sealed class PcHealthAssessmentServiceTests
{
    private static WindowsEventItem Event(string severity, int count = 1) =>
        new(DateTime.Now, "Error", "TestProvider", 1, "Details", "Test event", "Explanation", "Test")
        {
            Severity = severity,
            Recommendation = "Check details",
            Occurrences = Enumerable.Range(0, count)
                .Select(i => new WindowsEventOccurrence(DateTime.Now.AddMinutes(-i), "Details"))
                .ToArray()
        };

    [Fact]
    public void WithoutEventAnalysis_ReturnsInsufficientDataAndNoScore()
    {
        var result = PcHealthAssessmentService.Evaluate([], false, false);

        Assert.Null(result.Score);
        Assert.Contains("Недостаточно", result.Status);
        Assert.Empty(result.Findings);
    }

    [Fact]
    public void EmptyEventLog_DoesNotClaimPcIsHealthy()
    {
        var result = PcHealthAssessmentService.Evaluate([], true, true);

        Assert.Equal(100, result.Score);
        Assert.Contains("Нет выраженных", result.Status);
        Assert.Contains("не доказательство", result.Summary);
        Assert.Contains("SMART", result.Disclaimer);
    }

    [Fact]
    public void HighSeverityRepeatedEventsReduceScoreMoreThanLowSeverity()
    {
        var low = PcHealthAssessmentService.Evaluate([Event("Низкая", 3)], true, false);
        var high = PcHealthAssessmentService.Evaluate([Event("Высокая", 3)], true, false);

        Assert.True(high.Score < low.Score);
        Assert.Equal(3, Assert.Single(high.Findings).Occurrences);
    }

    [Fact]
    public void RepeatedEventsHaveCappedPenalty()
    {
        var few = PcHealthAssessmentService.Evaluate([Event("Высокая", 3)], true, false);
        var many = PcHealthAssessmentService.Evaluate([Event("Высокая", 100)], true, false);

        Assert.True(many.Score >= 0);
        Assert.True(few.Score > many.Score);
        Assert.Equal(55, many.Score);
    }

    [Fact]
    public void EnglishAssessmentUsesEnglishStatus()
    {
        var result = PcHealthAssessmentService.Evaluate([Event("High")], true, false, true);

        Assert.Equal("Needs attention", result.Status);
        Assert.Contains("not available yet", result.Coverage);
    }
}
