using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Providers.Chocolatey.Installer;
using WinProvision.Providers.Chocolatey.Interop;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class ChocolateyInstallerBusyTests
{
    private const int Busy = 1618;

    private static async Task<(OperationResult Result, int Runs, int Waits)> InstallAsync(params int[] exitCodes)
    {
        var codes = new Queue<int>(exitCodes);
        var files = new FakeChocolateyFiles();
        files.ExistingFiles.Add(files.ChocoExecutable);
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(codes.Dequeue(), "", "", TimedOut: false));
        var elevation = new WinProvisionElevationService(
            new FakeExecutionEnvironment(PrivilegeLevel.Administrator), new FakeToolLocator(), () => false,
            new FixedElevationPolicy(), new ElevationCache(runner));
        var waits = 0;
        var installer = new ChocolateyInstaller(new ChocolateyClient(runner, files), elevation,
            _ => { waits++; return Task.CompletedTask; });

        var result = await installer.InstallAsync(new InstallRequest(new PackageIdentity(ChocolateyIdentity.ProviderId, "git")));
        return (result, runner.Calls.Count, waits);
    }

    [Fact]
    public async Task WaitsAndRetriesOnceWhenTheInstallerIsBusy()
    {
        var (result, runs, waits) = await InstallAsync(Busy, 0);

        Assert.True(result.IsSuccess);
        Assert.Equal((2, 1), (runs, waits));
    }

    [Fact]
    public async Task ReportsTheLockWhenItStaysBusy()
    {
        var (result, runs, waits) = await InstallAsync(Busy, Busy);

        Assert.Equal(OperationErrorCode.InstallerLocked, result.ErrorCode);
        Assert.Equal((2, 1), (runs, waits));
    }

    [Fact]
    public async Task RefusedUacIsReportedAsElevationRequired()
    {
        var files = new FakeChocolateyFiles();
        files.ExistingFiles.Add(files.ChocoExecutable);
        var installer = new ChocolateyInstaller(
            new ChocolateyClient(new FakeProcessRunner(_ => new ProcessRunResult(999, "", "", TimedOut: false)), files),
            new ElevatorWrapper());

        var result = await installer.InstallAsync(new InstallRequest(new PackageIdentity(ChocolateyIdentity.ProviderId, "git")));

        Assert.Equal(OperationErrorCode.ElevationRequired, result.ErrorCode);
    }

    private sealed class ElevatorWrapper : IElevationService
    {
        public Task<OperationResult<ElevatedCommand>> PrepareAsync(
            string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(new ElevatedCommand(ElevatorCommandLine.ExecutableName, [fileName, .. arguments])));
    }

    [Fact]
    public async Task OtherFailuresAreNotRetried()
    {
        var (result, runs, waits) = await InstallAsync(1);

        Assert.Equal(OperationErrorCode.ProcessNonZeroExit, result.ErrorCode);
        Assert.Equal((1, 0), (runs, waits));
    }
}
