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
            FindArpEntry = (_, _) => @"ARP\User\X64\App"
        };

        var result = await orchestrator.UninstallAsync(new UninstallRequest(new PackageIdentity("winget", "A.App", "winget")));

        Assert.Equal(expected, result.IsSuccess);
        Assert.Equal(expected ? 1 : 0, localRuns);
    }

    private sealed class Failing(OperationErrorCode code) : IWinGetComInstaller
    {
        public Task<ComOperationOutcome> ExecuteAsync(ComOperationRequest request, bool needsElevation,
            IProgress<OperationProgress>? progress, CancellationToken cancellationToken) =>
            Task.FromResult(new ComOperationOutcome(OperationResult.Fail(code, "falha"), true));
    }

    private sealed class OneInstalled : WinProvision.Providers.WinGet.ComCatalog.IWinGetComCatalog
    {
        public Task<IReadOnlyList<WinProvision.Providers.WinGet.ComCatalog.InstallerTraits>> GetInstallerTraitsAsync(
            string packageId, string? version, PackageScope scope, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<WinProvision.Providers.WinGet.ComCatalog.InstallerTraits>>([]);

        public Task<IReadOnlyList<PackageSearchResult>> SearchAsync(string query, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PackageSearchResult>>([]);

        public Task<IReadOnlyList<InstalledPackage>> ListInstalledAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<InstalledPackage>>(
                [new(new PackageIdentity("winget", "A.App", "winget"), "App", "1.0", null)]);

        public Task<IReadOnlyList<InstalledPackage>> ListUpgradesAsync(bool includeUnknown, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<InstalledPackage>>([]);
    }
}
