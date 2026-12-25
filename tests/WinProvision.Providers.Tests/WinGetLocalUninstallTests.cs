using System.ComponentModel;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.Storage;
using WinProvision.Providers.WinGet.Installer;
using WinProvision.Providers.WinGet.Interop;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class WinGetLocalUninstallTests
{
    private const int CancelledByUserCode = unchecked((int)0x8A15010C);

    private static WinGetClient NewClient(FakeProcessRunner runner)
    {
        var files = new FakeWinGetFiles();
        files.ExistingFiles.Add(files.WinGetAlias);
        return new WinGetClient(runner, new FakeToolLocator(), files);
    }

    [Fact]
    public async Task SteamArpPackageUsesLocalUninstallerDirectlyWithoutInvokingWinGet()
    {
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(0, string.Empty, string.Empty, TimedOut: false));
        var steamLaunched = false;
        var steamStates = new Queue<bool>([true, false]);
        var local = new LocalUninstaller(
            (_, _, _, _, _) => throw new InvalidOperationException("Não deve executar processo direto para Steam."),
            isSteamRegistered: _ => steamStates.Dequeue(),
            launchSteam: (_, _) => steamLaunched = true,
            delay: (_, _) => Task.CompletedTask,
            steamPollInterval: TimeSpan.FromMilliseconds(5),
            steamTimeout: TimeSpan.FromSeconds(1));

        var installer = new WinGetInstaller(
            NewClient(runner),
            readArpUninstall: _ => new ArpUninstallInfo(
                @"C:\Program Files (x86)\Steam\steam.exe steam://uninstall/730",
                null,
                IsMachineWide: true,
                IsWindowsInstaller: false),
            localUninstaller: local);

        var request = new UninstallRequest(new PackageIdentity("winget", @"ARP\Machine\X64\Steam App 730", Source: null));
        var result = await installer.UninstallAsync(request, "winget.exe");

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(steamLaunched);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task LocalArpPackageFallsBackToLocalUninstallerWhenWinGetFails()
    {
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(unchecked((int)0x8A150001), string.Empty, string.Empty, TimedOut: false));
        string? fallbackExe = null;
        IReadOnlyList<string>? fallbackArgs = null;
        var local = new LocalUninstaller(
            (exe, args, _, _, _) =>
            {
                fallbackExe = exe;
                fallbackArgs = args;
                return Task.FromResult(OperationResults.Ok(new ProcessRunResult(0, string.Empty, string.Empty, TimedOut: false)));
            });

        var installer = new WinGetInstaller(
            NewClient(runner),
            readArpUninstall: _ => new ArpUninstallInfo(
                @"C:\Program Files\MeuApp\unins000.exe",
                null,
                IsMachineWide: false,
                IsWindowsInstaller: false),
            localUninstaller: local);

        var request = new UninstallRequest(new PackageIdentity("winget", @"ARP\User\X64\MeuApp", Source: null), Silent: true);
        var result = await installer.UninstallAsync(request, "winget.exe");

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Single(runner.Calls);
        Assert.Equal(@"C:\Program Files\MeuApp\unins000.exe", fallbackExe);
        Assert.Equal(["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART"], fallbackArgs);
    }

    [Theory]
    [InlineData(0, OperationStatus.Success)]
    [InlineData(CancelledByUserCode, OperationStatus.Cancelled)]
    public async Task LocalArpPackageDoesNotFallbackOnSuccessOrUserCancellation(int winGetExitCode, OperationStatus expectedStatus)
    {
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(winGetExitCode, string.Empty, string.Empty, TimedOut: false));
        var fallbackCalled = false;
        var local = new LocalUninstaller(
            (_, _, _, _, _) =>
            {
                fallbackCalled = true;
                return Task.FromResult(OperationResults.Ok(new ProcessRunResult(0, string.Empty, string.Empty, TimedOut: false)));
            });

        var installer = new WinGetInstaller(
            NewClient(runner),
            readArpUninstall: _ => new ArpUninstallInfo(
                @"C:\Program Files\MeuApp\unins000.exe",
                null,
                IsMachineWide: false,
                IsWindowsInstaller: false),
            localUninstaller: local);

        var request = new UninstallRequest(new PackageIdentity("winget", @"ARP\User\X64\MeuApp", Source: null));
        var result = await installer.UninstallAsync(request, "winget.exe");

        Assert.Equal(expectedStatus, result.Status);
        Assert.False(fallbackCalled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefusedElevationIsFinalAndNeverAsksAgain(bool refusedByTheElevatorItself)
    {
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(ElevatorCommandLine.ErrorExitCode, string.Empty, string.Empty, TimedOut: false));
        var elevation = new CountingElevation(refusedByTheElevatorItself);
        var installer = new WinGetInstaller(
            NewClient(runner),
            elevation: elevation,
            readArpUninstall: _ => new ArpUninstallInfo(@"C:\Program Files\MeuApp\unins000.exe", null, IsMachineWide: true, IsWindowsInstaller: false));

        var result = await installer.UninstallAsync(
            new UninstallRequest(new PackageIdentity("winget", @"ARP\Machine\X64\MeuApp", Source: null)) { RunElevated = true }, "winget.exe");

        Assert.Equal(OperationStatus.RequiresElevation, result.Status);
        Assert.Equal(1, elevation.Requests);
        Assert.Equal(refusedByTheElevatorItself ? 1 : 0, runner.Calls.Count);
    }

    private sealed class CountingElevation(bool wraps) : IElevationService
    {
        public int Requests { get; private set; }

        public Task<OperationResult<ElevatedCommand>> PrepareAsync(
            string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
        {
            Requests++;
            return Task.FromResult(wraps
                ? OperationResults.Ok(new ElevatedCommand(ElevatorCommandLine.ExecutableName, [fileName, .. arguments]))
                : OperationResults.Fail<ElevatedCommand>(OperationErrorCode.ElevationRequired, "recusado"));
        }
    }

    [Fact]
    public async Task PerUserUninstallerThatNeedsAdministratorIsRepeatedThroughTheElevator()
    {
        const string uninstaller = @"C:\Users\Fulano\AppData\Local\MeuApp\unins000.exe";
        var runner = new FakeProcessRunner(call => call.FileName switch
        {
            "winget.exe" => new ProcessRunResult(unchecked((int)0x8A150001), string.Empty, string.Empty, TimedOut: false),
            uninstaller => throw new Win32Exception(740),
            _ => new ProcessRunResult(3010, string.Empty, string.Empty, TimedOut: false)
        });
        var elevation = new CountingElevation(wraps: true);
        var installer = new WinGetInstaller(
            NewClient(runner),
            elevation: elevation,
            readArpUninstall: _ => new ArpUninstallInfo(uninstaller, null, IsMachineWide: false, IsWindowsInstaller: false));

        var result = await installer.UninstallAsync(
            new UninstallRequest(new PackageIdentity("winget", @"ARP\User\X64\MeuApp", Source: null)), "winget.exe");

        Assert.Equal(OperationStatus.NeedsReboot, result.Status);
        Assert.Equal(["winget.exe", uninstaller, ElevatorCommandLine.ExecutableName], runner.Calls.Select(call => call.FileName));
        Assert.Equal(1, elevation.Requests);
    }

    [Fact]
    public async Task RemotePackageNeverReadsArpOrTriggersFallback()
    {
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(1, string.Empty, string.Empty, TimedOut: false));
        var arpRead = false;
        var fallbackCalled = false;
        var local = new LocalUninstaller(
            (_, _, _, _, _) =>
            {
                fallbackCalled = true;
                return Task.FromResult(OperationResults.Ok(new ProcessRunResult(0, string.Empty, string.Empty, TimedOut: false)));
            });

        var installer = new WinGetInstaller(
            NewClient(runner),
            readArpUninstall: _ =>
            {
                arpRead = true;
                return new ArpUninstallInfo(@"C:\Program Files\App\unins000.exe", null, false, false);
            },
            localUninstaller: local);

        var request = new UninstallRequest(new PackageIdentity("winget", @"ARP\Machine\X64\Fake", Source: "winget"));
        var result = await installer.UninstallAsync(request, "winget.exe");

        Assert.Equal(OperationStatus.Failed, result.Status);
        Assert.False(arpRead);
        Assert.False(fallbackCalled);
    }
}
