using Microsoft.Management.Deployment;
using WinProvision.Providers.WinGet.ComInstaller;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class ComProgressMeterTests
{
    private const long Mb = 1048576;

    [Fact]
    public void Download_reports_percentage_bytes_and_speed()
    {
        var clock = new ManualClock();
        var meter = new ComProgressMeter("Vendor.App", clock);
        meter.Read(Downloading(0, 40));
        clock.Ticks += TimeSpan.TicksPerSecond * 2;

        var progress = meter.Read(Downloading(10, 40))!;

        Assert.Equal(25, progress.Percentage);
        Assert.Equal(10 * Mb, progress.BytesProcessed);
        Assert.Equal(40 * Mb, progress.TotalBytes);
        Assert.Contains("25%", progress.Message);
        Assert.Contains("MB/s", progress.Message);
    }

    [Fact]
    public void Repeated_values_are_not_reported_again()
    {
        var meter = new ComProgressMeter("Vendor.App", new ManualClock());

        Assert.NotNull(meter.Read(Downloading(10, 40)));
        Assert.Null(meter.Read(Downloading(10, 40)));
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(0.5, 50d)]
    [InlineData(1, null)]
    public void Installation_is_determinate_only_between_the_extremes(double fraction, double? expected)
    {
        var meter = new ComProgressMeter("Vendor.App", new ManualClock());

        var progress = meter.Read(new InstallProgress
        {
            State = PackageInstallProgressState.Installing,
            InstallationProgress = fraction
        })!;

        Assert.Equal(expected, progress.Percentage);
    }

    [Fact]
    public void Uninstall_reports_its_percentage()
    {
        var meter = new ComProgressMeter("Vendor.App", new ManualClock());

        var progress = meter.Read(new UninstallProgress
        {
            State = PackageUninstallProgressState.Uninstalling,
            UninstallationProgress = 0.3
        })!;

        Assert.Equal(30, progress.Percentage!.Value, 3);
    }

    private static InstallProgress Downloading(long done, long total) => new()
    {
        State = PackageInstallProgressState.Downloading,
        BytesDownloaded = (ulong)(done * Mb),
        BytesRequired = (ulong)(total * Mb),
        DownloadProgress = (double)done / total
    };

    private sealed class ManualClock : TimeProvider
    {
        public long Ticks { get; set; }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Ticks;
    }
}
