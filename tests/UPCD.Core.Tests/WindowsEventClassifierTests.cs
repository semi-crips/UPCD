using UPCD.App.Services;
using UPCD.App.Models;
using Xunit;

namespace UPCD.Core.Tests;

public sealed class WindowsEventClassifierTests
{
    [Theory]
    [InlineData("Microsoft-Windows-Kernel-Power", 41, "Power")]
    [InlineData("EventLog", 6008, "Power")]
    [InlineData("Microsoft-Windows-WHEA-Logger", 18, "Hardware")]
    [InlineData("Display", 4101, "Graphics")]
    [InlineData("nvlddmkm", 153, "Graphics")]
    [InlineData("Disk", 7, "Storage")]
    [InlineData("storahci", 129, "Storage")]
    public void KnownEvents_AreClassifiedCautiously(string provider, int id, string expectedCategory)
    {
        var result = WindowsEventLogService.Classify(provider, id, 2);
        Assert.Equal(expectedCategory, result.Category);
        Assert.False(string.IsNullOrWhiteSpace(result.Explanation));
        Assert.False(string.IsNullOrWhiteSpace(result.Recommendation));
        Assert.False(string.IsNullOrWhiteSpace(result.Severity));
    }

    [Theory]
    [InlineData("BugCheck", 1001, "Crash", "Blue screen report (BSOD)")]
    [InlineData("Service Control Manager", 7031, "Service", "A Windows service terminated unexpectedly")]
    [InlineData("DistributedCOM", 10016, "Windows", "DistributedCOM warning")]
    [InlineData("Microsoft-Windows-Resource-Exhaustion-Detector", 2004, "Memory", "System resource or memory exhaustion")]
    [InlineData("Microsoft-Windows-Kernel-PnP", 219, "Device", "A device driver failed to load")]
    [InlineData("Microsoft-Windows-FilterManager", 11, "Driver", "Windows file-system filter event")]
    public void CommonWindowsEvents_GetSpecificCautiousGuidance(string provider, int id, string category, string englishTitle)
    {
        var result = WindowsEventLogService.Classify(provider, id, 2, true);

        Assert.Equal(category, result.Category);
        Assert.Equal(englishTitle, result.Title);
        Assert.False(string.IsNullOrWhiteSpace(result.Explanation));
        Assert.False(string.IsNullOrWhiteSpace(result.Recommendation));
        Assert.False(string.IsNullOrWhiteSpace(result.Severity));
    }

    [Fact]
    public void UnknownError_UsesGenericClassification()
    {
        var result = WindowsEventLogService.Classify("SomeProvider", 9999, 2);
        Assert.Equal("Error", result.Category);
        Assert.Contains("может быть единичной", result.Explanation);
        Assert.Contains("ID", result.Recommendation);
    }

    [Fact]
    public void EnglishClassification_ReturnsEnglishGuidance()
    {
        var result = WindowsEventLogService.Classify("Microsoft-Windows-Kernel-Power", 41, 2, true);
        Assert.Equal("Unexpected shutdown", result.Title);
        Assert.Equal("High", result.Severity);
        Assert.Contains("PSU fault", result.Recommendation);
    }

    [Fact]
    public void RepeatedEvents_AreGroupedAndAllDetailsArePreserved()
    {
        var firstTime = new DateTime(2026, 12, 1, 1, 0, 0);
        var secondTime = firstTime.AddMinutes(2);
        var first = new WindowsEventItem(firstTime, "Warning", "Microsoft-Windows-FilterManager", 11,
            "First event detail", "Windows warning", "A warning does not necessarily indicate a fault.", "Warning");
        var second = new WindowsEventItem(secondTime, "Warning", "Microsoft-Windows-FilterManager", 11,
            "Second event detail", "Windows warning", "A warning does not necessarily indicate a fault.", "Warning");

        var grouped = WindowsEventLogService.GroupEvents([first, second]);

        var item = Assert.Single(grouped);
        Assert.Equal(2, item.Count);
        Assert.Equal(secondTime, item.Time);
        Assert.Equal(new[] { "Second event detail", "First event detail" }, item.Occurrences.Select(x => x.Message));
    }

    [Fact]
    public void DifferentEventIds_AreNotGroupedTogether()
    {
        var first = new WindowsEventItem(DateTime.Now, "Warning", "Provider", 11, "A", "Warning", "Explanation", "Warning");
        var second = new WindowsEventItem(DateTime.Now, "Warning", "Provider", 12, "B", "Warning", "Explanation", "Warning");

        var grouped = WindowsEventLogService.GroupEvents([first, second]);

        Assert.Equal(2, grouped.Count);
    }
}