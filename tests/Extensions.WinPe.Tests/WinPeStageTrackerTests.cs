using WinProvision.Extensions.WinPe.Agent;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeStageTrackerTests
{
    [Theory]
    [InlineData("partition.CleanAndCreateOsLayout", WinPeUiStage.Disk)]
    [InlineData("partition.DownloadImage", WinPeUiStage.Download)]
    [InlineData("esd.download", WinPeUiStage.Download)]
    [InlineData("dism.apply", WinPeUiStage.Apply)]
    [InlineData("postapply.boot", WinPeUiStage.Boot)]
    [InlineData("postapply.oem", WinPeUiStage.Answer)]
    [InlineData("postapply.drivers", WinPeUiStage.Drivers)]
    [InlineData("ffu.capture", WinPeUiStage.Backup)]
    public void MapsProgressToScreenStage(string progressStage, WinPeUiStage expected) =>
        Assert.Equal(expected, WinPeStageTracker.FromProgress(progressStage));

    [Theory]
    [InlineData("partition.Countdown")]
    [InlineData("partition.done")]
    [InlineData("qualquer")]
    public void IgnoresProgressWithoutStage(string progressStage) =>
        Assert.Null(WinPeStageTracker.FromProgress(progressStage));
}
