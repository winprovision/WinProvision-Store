using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Core.Process;
using WinProvision.Core.Storage;
using WinProvision.Providers.WinGet.Bootstrap;
using WinProvision.Providers.WinGet.Catalog;
using WinProvision.Providers.WinGet.ComInstaller;
using WinProvision.Providers.WinGet.Installer;
using WinProvision.Providers.WinGet.Interop;
using WinProvision.Providers.WinGet.Inventory;
using WinProvision.Providers.WinGet.Orchestrator;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class WinGetUninstallFallbackTests
{
    [Theory]
    [InlineData(OperationErrorCode.ProcessNonZeroExit, true)]
    [InlineData(OperationErrorCode.ProviderUnavailable, false)] // política
    [InlineData(OperationErrorCode.ElevationRequired, false)]
    public async Task UsesTheRegisteredUninstallerOnlyWhenTheUninstallerFailed(OperationErrorCode code, bool expected)
    {
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(0, string.Empty, string.Empty, TimedOut: false));
        var files = new FakeWinGetFiles();
        files.ExistingFiles.Add(files.WinGetAlias);
        var client = new WinGetClient(runner, new FakeToolLocator(), files);
        var environment = new FakeExecutionEnvironment(PrivilegeLevel.StandardUser);
        var localRuns = 0;
        var local = new LocalUninstaller((_, _, _, _, _) =>
        {
            localRuns++;
            return Task.FromResult(OperationResults.Ok(new ProcessRunResult(0, "", "", false)));
        }, isRegistered: _ => false);
        var installer = new WinGetInstaller(client, _ => Task.CompletedTask,
            readArpUninstall: _ => new ArpUninstallInfo("x.exe", @"""C:\\App\\u.exe"" /S", false, false),
            localUninstaller: local);
        var orchestrator = new WinGetOrchestrator(client, new WinGetBootstrap(client, files, environment),
            new WinGetCatalog(client), new WinGetInventory(client), installer, environment)
        {
            ComCatalog = new OneInstalled(),
            ComInstaller = new Failing(code),
            FindArpEntry = (_, _) => @"ARP\User\X64\App",
            IsArpRegistered = _ => localRuns == 0,
            UninstallerNeedsElevation = _ => false
        };

        var result = await orchestrator.UninstallAsync(new UninstallRequest(new PackageIdentity("winget", "A.App", "winget")));

        Assert.Equal(expected, result.IsSuccess);
        Assert.Equal(expected ? 1 : 0, localRuns);
    }

    [Theory]
    [InlineData(3, true)]            // o desinstalador ainda roda por alguns segundos
    [InlineData(int.MaxValue, false)] // nunca saiu do registro
    public async Task SuccessWaitsUntilTheProgramLeavesTheRegistry(int checksWhileRegistered, bool expected)
    {
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(0, string.Empty, string.Empty, TimedOut: false));
        var files = new FakeWinGetFiles();
        files.ExistingFiles.Add(files.WinGetAlias);
        var client = new WinGetClient(runner, new FakeToolLocator(), files);
        var environment = new FakeExecutionEnvironment(PrivilegeLevel.StandardUser);
        var checks = 0;
        var orchestrator = new WinGetOrchestrator(client, new WinGetBootstrap(client, files, environment),
            new WinGetCatalog(client), new WinGetInventory(client), new WinGetInstaller(client, _ => Task.CompletedTask),
            environment)
        {
            ComCatalog = new OneInstalled(),
            ComInstaller = new Succeeding(),
            FindArpEntry = (_, _) => @"ARP\User\X64\App",
            UninstallerNeedsElevation = _ => false,
            IsArpRegistered = _ => checks++ < checksWhileRegistered,
            Delay = (_, _) => Task.CompletedTask
        };

        var result = await orchestrator.UninstallAsync(new UninstallRequest(new PackageIdentity("winget", "A.App", "winget")));

        Assert.Equal(expected, result.IsSuccess);
        Assert.False(orchestrator.InstalledSnapshot.TryGet(out _));
    }

    [Theory]
    [InlineData(OperationErrorCode.ProcessNonZeroExit, false, true)]
    [InlineData(OperationErrorCode.Timeout, false, true)]
    [InlineData(OperationErrorCode.ProcessNonZeroExit, true, false)]
    public async Task AFailureBecomesSuccessOnlyWhenTheProgramLeftTheRegistry(OperationErrorCode code, bool stillRegistered, bool expected)
    {
        var orchestrator = NewOrchestrator(_ => 0, new OneInstalled(), new Failing(code));
        orchestrator.FindArpEntry = (_, _) => @"ARP\User\X64\App";
        orchestrator.IsArpRegistered = _ => stillRegistered;

        var result = await orchestrator.UninstallAsync(new UninstallRequest(new PackageIdentity("winget", "A.App", "winget")));

        Assert.Equal(expected, result.IsSuccess);
    }

    [Theory]
    [InlineData(true, true)]   // o catálogo conhece o id: já foi removido
    [InlineData(false, false)] // id inexistente continua erro
    public async Task AnAbsentPackageIsASuccessOnlyWhenTheCatalogKnowsIt(bool known, bool expected)
    {
        var orchestrator = NewOrchestrator(
            arguments => arguments[0] == "show" && known ? 0 : NoApplicationsFound, new Listing(() => []), null);

        var result = await orchestrator.UninstallAsync(new UninstallRequest(new PackageIdentity("winget", "A.App", "winget")));

        Assert.Equal(expected, result.IsSuccess);
        if (!expected)
            Assert.Equal(OperationErrorCode.PackageNotFound, result.ErrorCode);
    }

    [Fact]
    public async Task ARegistryOnlyProgramCanBeUninstalledTwice()
    {
        const string id = @"ARP\User\X64\App";
        var installed = true;
        var orchestrator = NewOrchestrator(arguments =>
        {
            if (arguments[0] != "uninstall" || !installed)
                return NoApplicationsFound;
            installed = false;
            return 0;
        }, new Listing(() => installed ? [new(new PackageIdentity("winget", id), "App", "1.0", null)] : []), null);
        orchestrator.IsArpRegistered = _ => installed;

        Assert.True((await orchestrator.UninstallAsync(new UninstallRequest(new PackageIdentity("winget", id)))).IsSuccess);
        Assert.True((await orchestrator.UninstallAsync(new UninstallRequest(new PackageIdentity("winget", id)))).IsSuccess);
        Assert.False((await orchestrator.UninstallAsync(new UninstallRequest(new PackageIdentity("winget", id + "2")))).IsSuccess);
    }

    [Fact]
    public async Task ANotFoundAnswerStandsWhileThePackageIsListed()
    {
        var orchestrator = NewOrchestrator(
            arguments => arguments[0] == "show" ? 0 : NoApplicationsFound, new OneInstalled(), null);
        orchestrator.FindArpEntry = (_, _) => null;

        var result = await orchestrator.UninstallAsync(new UninstallRequest(new PackageIdentity("winget", "A.App", "winget")));

        Assert.Equal(OperationErrorCode.PackageNotFound, result.ErrorCode);
    }

    private const int NoApplicationsFound = unchecked((int)0x8A150014);

    private static WinGetOrchestrator NewOrchestrator(Func<IReadOnlyList<string>, int> exitCode,
        WinProvision.Providers.WinGet.ComCatalog.IWinGetComCatalog catalog, IWinGetComInstaller? com)
    {
        var runner = new FakeProcessRunner(options => new ProcessRunResult(exitCode(options.Arguments), ShowOutput, string.Empty, TimedOut: false));
        var files = new FakeWinGetFiles();
        files.ExistingFiles.Add(files.WinGetAlias);
        var client = new WinGetClient(runner, new FakeToolLocator(), files);
        var environment = new FakeExecutionEnvironment(PrivilegeLevel.StandardUser);
        return new WinGetOrchestrator(client, new WinGetBootstrap(client, files, environment),
            new WinGetCatalog(client), new WinGetInventory(client),
            new WinGetInstaller(client, _ => Task.CompletedTask, readArpUninstall: _ => null), environment)
        {
            ComCatalog = catalog,
            ComInstaller = com,
            Delay = (_, _) => Task.CompletedTask
        };
    }

    private const string ShowOutput = "Found App [A.App]\nVersion: 1.0\nPublisher: A\n";

    private sealed class Succeeding : IWinGetComInstaller
    {
        public Task<ComOperationOutcome> ExecuteAsync(ComOperationRequest request, bool needsElevation,
            IProgress<OperationProgress>? progress, CancellationToken cancellationToken) =>
            Task.FromResult(new ComOperationOutcome(OperationResult.Ok("ok"), false));
    }

    [Theory]
    [InlineData(1602, OperationStatus.Cancelled)]
    [InlineData(unchecked((int)0x8A150005), OperationStatus.Cancelled)]
    [InlineData(unchecked((int)0x8A150077), OperationStatus.Cancelled)]
    [InlineData(unchecked((int)0x8A15004F), OperationStatus.Success)]
    [InlineData(unchecked((int)0x8A15010E), OperationStatus.Success)]
    [InlineData(unchecked((int)0x8A150011), OperationStatus.Failed)]
    public void KnownExitCodesHaveTheirOwnOutcome(int code, OperationStatus expected) =>
        Assert.Equal(expected, WinGetInstaller.MapOutcome(WinGetInstallAction.Install, code, "A.App").Status);

    [Fact]
    public async Task InstallerThatRefusesAdministratorRunsAgainWithoutElevation()
    {
        var runner = new FakeProcessRunner(start => new ProcessRunResult(
            start.FileName == "elevator.exe" ? WinGetOutcomes.ElevationProhibited : 0, string.Empty, string.Empty, false));
        var files = new FakeWinGetFiles();
        files.ExistingFiles.Add(files.WinGetAlias);
        var installer = new WinGetInstaller(new WinGetClient(runner, new FakeToolLocator(), files), _ => Task.CompletedTask,
            elevation: new WinGetInstallerOrchestratorTests.WrappingElevation());

        var result = await installer.InstallAsync(
            new InstallRequest(new PackageIdentity("winget", "A.App", "winget"), Scope: PackageScope.Machine), files.WinGetAlias);

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(["elevator.exe", files.WinGetAlias], runner.Calls.Select(call => call.FileName));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(unchecked((int)0x8A150030), false)] // sem elevação também falha: não volta ao Elevator
    public async Task UninstallerThatRefusesAdministratorRunsOnceMoreWithoutElevation(int plainExitCode, bool expected)
    {
        var runs = 0;
        var runner = new FakeProcessRunner(start => ++runs > 4
            ? throw new InvalidOperationException("Repetição sem fim.")
            : new ProcessRunResult(start.FileName == "elevator.exe" ? WinGetOutcomes.ElevationProhibited : plainExitCode,
                string.Empty, string.Empty, false));
        var files = new FakeWinGetFiles();
        files.ExistingFiles.Add(files.WinGetAlias);
        var installer = new WinGetInstaller(new WinGetClient(runner, new FakeToolLocator(), files), _ => Task.CompletedTask,
            elevation: new WinGetInstallerOrchestratorTests.WrappingElevation());

        var result = await installer.UninstallAsync(
            new UninstallRequest(new PackageIdentity("winget", "A.App", "winget")) { RunElevated = true }, files.WinGetAlias);

        Assert.Equal(expected, result.IsSuccess);
        Assert.Equal(["elevator.exe", files.WinGetAlias], runner.Calls.Select(call => call.FileName));
    }

    [Theory]
    // O escopo é ambíguo pelo nome, mas a entrada encontrada é de todos os usuários: o WinGet inteiro roda elevado.
    [InlineData(@"ARP\Machine\X64\App", true, new[] { "elevator.exe", "winget" })]
    // Só do usuário e com manifesto de administrador: o desinstalador registrado, direto pelo Elevator.
    [InlineData(@"ARP\User\X64\App", true, new[] { "elevator.exe", @"C:\App\u.exe" })]
    [InlineData(@"ARP\User\X64\App", false, new[] { "winget" })]
    public async Task UninstallerThatWillAskForAdministratorStartsThroughTheElevator(string arpId, bool needsElevation, string[] expected)
    {
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(3010, string.Empty, string.Empty, TimedOut: false));
        var files = new FakeWinGetFiles();
        files.ExistingFiles.Add(files.WinGetAlias);
        var client = new WinGetClient(runner, new FakeToolLocator(), files);
        var environment = new FakeExecutionEnvironment(PrivilegeLevel.StandardUser);
        var installer = new WinGetInstaller(client, _ => Task.CompletedTask,
            elevation: new WinGetInstallerOrchestratorTests.WrappingElevation(),
            readArpUninstall: _ => new ArpUninstallInfo("x.exe", @"""C:\App\u.exe"" /S", false, false));
        var orchestrator = new WinGetOrchestrator(client, new WinGetBootstrap(client, files, environment),
            new WinGetCatalog(client), new WinGetInventory(client), installer, environment)
        {
            ComCatalog = new OneInstalled(),
            FindArpEntry = (_, _) => arpId,
            UninstallerNeedsElevation = _ => needsElevation
        };

        var result = await orchestrator.UninstallAsync(new UninstallRequest(new PackageIdentity("winget", "A.App", "winget")));

        Assert.Equal(OperationStatus.NeedsReboot, result.Status);
        var call = Assert.Single(runner.Calls);
        string[] started = call.FileName == "elevator.exe" ? [call.FileName, call.Arguments[0]] : [call.FileName];
        Assert.Equal(expected.Select(name => name == "winget" ? files.WinGetAlias : name), started);
    }

    private sealed class Failing(OperationErrorCode code) : IWinGetComInstaller
    {
        public Task<ComOperationOutcome> ExecuteAsync(ComOperationRequest request, bool needsElevation,
            IProgress<OperationProgress>? progress, CancellationToken cancellationToken) =>
            Task.FromResult(new ComOperationOutcome(OperationResult.Fail(code, "falha"), true));
    }

    private sealed class OneInstalled() : Listing(() => [new(new PackageIdentity("winget", "A.App", "winget"), "App", "1.0", null)]);

    private class Listing(Func<IReadOnlyList<InstalledPackage>> installed) : WinProvision.Providers.WinGet.ComCatalog.IWinGetComCatalog
    {
        public Task<IReadOnlyList<WinProvision.Providers.WinGet.ComCatalog.InstallerTraits>> GetInstallerTraitsAsync(
            string packageId, string? version, PackageScope scope, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<WinProvision.Providers.WinGet.ComCatalog.InstallerTraits>>([]);

        public Task<IReadOnlyList<PackageSearchResult>> SearchAsync(string query, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PackageSearchResult>>([]);

        public Task<IReadOnlyList<InstalledPackage>> ListInstalledAsync(CancellationToken cancellationToken) =>
            Task.FromResult(installed());

        public Task<IReadOnlyList<InstalledPackage>> ListUpgradesAsync(bool includeUnknown, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<InstalledPackage>>([]);
    }
}
