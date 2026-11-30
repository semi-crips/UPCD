using UPCD.App.Services;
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
    }

    [Fact]
    public void UnknownError_UsesGenericClassification()
    {
        var result = WindowsEventLogService.Classify("SomeProvider", 9999, 2);
        Assert.Equal("Error", result.Category);
        Assert.Contains("may be isolated", result.Explanation);
    }
}