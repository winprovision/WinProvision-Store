using WinProvision.Providers.Provisioning.Unattend;
using Xunit;
using static WinProvision.Provisioning.Unattend.Tests.TestPlans;

namespace WinProvision.Provisioning.Unattend.Tests;

public sealed class SystemStorageSettingsTests
{
    [Fact]
    public void Disable8Dot3AndCustomPagingRunInSpecializeEvenInNativeMode()
    {
        var plan = new UnattendPlan
        {
            DiskAndPe = new() { PeMode = UnattendPeMode.Native },
            System = new()
            {
                Disable8Dot3Names = true,
                PagingFile = UnattendPagingFileMode.Custom,
                PagingInitialMb = 2048,
                PagingMaximumMb = 8192,
            },
        };

        var doc = UnattendXmlBuilder.BuildDocument(plan);
        var script = Files(doc)["Specialize.ps1"];

        Assert.Contains("fsutil.exe 8dot3name set C: 1;", script, StringComparison.Ordinal);
        Assert.Contains("NtfsDisable8dot3NameCreation", script, StringComparison.Ordinal);
        Assert.Contains("fsutil.exe 8dot3name strip /s /f C:\\;", script, StringComparison.Ordinal);
        Assert.Contains("PagingFiles", script, StringComparison.Ordinal);
        Assert.Contains("\"C:\\pagefile.sys 2048 8192\"", script, StringComparison.Ordinal);
    }

    [Fact]
    public void DisabledPagingWritesEmptyPagingFilesInSpecialize()
    {
        var plan = new UnattendPlan
        {
            DiskAndPe = new() { PeMode = UnattendPeMode.Interactive },
            System = new() { PagingFile = UnattendPagingFileMode.None },
        };

        var doc = UnattendXmlBuilder.BuildDocument(plan);
        var script = Files(doc)["Specialize.ps1"];

        Assert.Contains("PagingFiles", script, StringComparison.Ordinal);
        Assert.Contains("/d \"\" /f;", script, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidCustomPagingFailsValidationInSystemSection()
    {
        var plan = new UnattendPlan
        {
            DiskAndPe = new() { PeMode = UnattendPeMode.Native },
            System = new()
            {
                PagingFile = UnattendPagingFileMode.Custom,
                PagingInitialMb = 4096,
                PagingMaximumMb = 1024,
            },
        };

        var result = UnattendValidator.Validate(plan);
        Assert.Contains(result.Errors, e => e.Code == "system.paging");
    }
}
