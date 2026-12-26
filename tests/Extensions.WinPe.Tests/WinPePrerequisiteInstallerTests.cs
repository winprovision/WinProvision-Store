using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPePrerequisiteInstallerTests
{
    [Fact]
    public async Task InstallOrRepairAsyncDoesNothingWhenReady()
    {
        var fake = new FakePackageInstaller();
        var installer = new WinPePrerequisiteInstaller(fake);
        var status = BuildStatus(WinPeEnvironmentHealth.Ready, true, true, true, "10.1.26100.9457", "10.1.26100.9457");

        var result = await installer.InstallOrRepairAsync(status);

        Assert.True(result.IsSuccess);
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task InstallOrRepairAsyncRefusesVersionMismatch()
    {
        var fake = new FakePackageInstaller();
        var installer = new WinPePrerequisiteInstaller(fake);
        var status = BuildStatus(
            WinPeEnvironmentHealth.VersionMismatch,
            true,
            true,
            true,
            "10.1.26100.9457",
            "10.1.26100.2454",
            "Versão divergente.");

        var result = await installer.InstallOrRepairAsync(status);

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Contains("divergente", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task InstallOrRepairAsyncRefusesUnsupportedLine()
    {
        var fake = new FakePackageInstaller();
        var installer = new WinPePrerequisiteInstaller(fake);
        var status = BuildStatus(
            WinPeEnvironmentHealth.UnsupportedLine,
            true,
            true,
            true,
            "10.1.28000.1",
            "10.1.28000.1",
            "Versão fora da linha suportada (10.1.26100.*).");

        var result = await installer.InstallOrRepairAsync(status);

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Contains("10.1.26100", result.Message);
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task InstallOrRepairAsyncDoesNothingWhenReadyWithHigherRevisionIn26100Line()
    {
        var fake = new FakePackageInstaller();
        var installer = new WinPePrerequisiteInstaller(fake);
        var status = BuildStatus(WinPeEnvironmentHealth.Ready, true, true, true, "10.1.26100.9999", "10.1.26100.9999");

        var result = await installer.InstallOrRepairAsync(status);

        Assert.True(result.IsSuccess);
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task InstallOrRepairAsyncInstallsAdkWithOverrideAndWinPeWithoutFeaturesOverride()
    {
        var fake = new FakePackageInstaller();
        var installer = new WinPePrerequisiteInstaller(fake);
        var status = BuildStatus(WinPeEnvironmentHealth.Missing, false, false, false, null, null);

        var result = await installer.InstallOrRepairAsync(status);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, fake.Calls.Count);

        var adk = fake.Calls[0];
        Assert.Equal(WinPeRequiredVersions.AdkWinGetPackageId, adk.PackageId);
        Assert.Equal(WinPeRequiredVersions.AdkAndWinPeVersion, adk.Version);
        Assert.Equal(WinPeRequiredVersions.AdkDeploymentToolsOverride, adk.OverrideArguments);

        var addon = fake.Calls[1];
        Assert.Equal(WinPeRequiredVersions.WinPeAddonWinGetPackageId, addon.PackageId);
        Assert.Equal(WinPeRequiredVersions.AdkAndWinPeVersion, addon.Version);
        Assert.Null(addon.OverrideArguments);
    }

    [Fact]
    public async Task InstallOrRepairAsyncInstallsOnlyWinPeAddonWhenAdkAndOscdimgAreReady()
    {
        var fake = new FakePackageInstaller();
        var installer = new WinPePrerequisiteInstaller(fake);
        var status = BuildStatus(WinPeEnvironmentHealth.Partial, true, false, true, "10.1.26100.9457", null);

        var result = await installer.InstallOrRepairAsync(status);

        Assert.True(result.IsSuccess);
        var call = Assert.Single(fake.Calls);
        Assert.Equal(WinPeRequiredVersions.WinPeAddonWinGetPackageId, call.PackageId);
        Assert.Equal(WinPeRequiredVersions.AdkAndWinPeVersion, call.Version);
        Assert.Null(call.OverrideArguments);
    }

    [Fact]
    public async Task InstallOrRepairAsyncStopsWhenAdkInstallFails()
    {
        var fake = new FakePackageInstaller(failFirst: true);
        var installer = new WinPePrerequisiteInstaller(fake);
        var status = BuildStatus(WinPeEnvironmentHealth.Missing, false, false, false, null, null);

        var result = await installer.InstallOrRepairAsync(status);

        Assert.False(result.IsSuccess);
        Assert.Single(fake.Calls);
        Assert.Equal(WinPeRequiredVersions.AdkWinGetPackageId, fake.Calls[0].PackageId);
    }

    private static WinPeEnvironmentStatus BuildStatus(
        WinPeEnvironmentHealth health,
        bool hasAdk,
        bool hasWinPe,
        bool hasOscdimg,
        string? adkVersion,
        string? winPeVersion,
        string? message = null) =>
        new(
            health,
            @"C:\Program Files (x86)\Windows Kits\10",
            new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, hasAdk, null, adkVersion),
            new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, hasWinPe, null, winPeVersion),
            new WinPeComponentStatus(WinPeComponentKind.Oscdimg, hasOscdimg, null, adkVersion),
            WinPeRequiredVersions.AdkAndWinPeVersion,
            message);

    private sealed record InstallCall(string PackageId, string Version, string? OverrideArguments);

    private sealed class FakePackageInstaller(bool failFirst = false) : IWinPePackageInstaller
    {
        public List<InstallCall> Calls { get; } = [];

        public Task<OperationResult> InstallPackageAsync(
            string packageId,
            string version,
            string? overrideArguments = null,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Calls.Add(new InstallCall(packageId, version, overrideArguments));
            if (failFirst && Calls.Count == 1)
                return Task.FromResult(OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit, "Falha simulada."));

            return Task.FromResult(OperationResult.Ok());
        }
    }
}
