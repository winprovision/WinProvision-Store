using Xunit;
using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Providers.WinGet.Bootstrap;
using WinProvision.Providers.WinGet.Catalog;
using WinProvision.Providers.WinGet.ComCatalog;
using WinProvision.Providers.WinGet.ComInstaller;
using WinProvision.Providers.WinGet.Installer;
using WinProvision.Providers.WinGet.Interop;
using WinProvision.Providers.WinGet.Inventory;
using WinProvision.Providers.WinGet.Orchestrator;

namespace WinProvision.Providers.Tests;

public sealed class WinGetComTests
{
    private static readonly PackageIdentity Vlc = new("winget", "VideoLAN.VLC", "winget");

    private static (WinGetOrchestrator Orchestrator, List<string> Commands) Build(int exitCode = 0)
    {
        var commands = new List<string>();
        var runner = new FakeProcessRunner(options =>
        {
            commands.Add(options.Arguments[0]);
            return new ProcessRunResult(exitCode, string.Empty, string.Empty, TimedOut: false);
        });
        var files = new FakeWinGetFiles();
        files.ExistingFiles.Add(files.WinGetAlias);
        var client = new WinGetClient(runner, new FakeToolLocator(), files);
        var environment = new FakeExecutionEnvironment(PrivilegeLevel.StandardUser);
        return (new WinGetOrchestrator(client, new WinGetBootstrap(client, files, environment), new WinGetCatalog(client),
            new WinGetInventory(client), new WinGetInstaller(client, _ => Task.CompletedTask), environment), commands);
    }

    [Theory]
    [InlineData(false, true)] // falhou antes do instalador: tenta a CLI
    [InlineData(true, false)] // instalador já começou: nunca repete
    public async Task FallsBackToCliOnlyWhenTheInstallerDidNotStart(bool started, bool expectsCli)
    {
        var (orchestrator, commands) = Build();
        var com = new FakeComInstaller(new ComOperationOutcome(
            OperationResult.Fail(OperationErrorCode.ProviderUnavailable, "falha"), started));
        orchestrator.ComInstaller = com;

        var result = await orchestrator.InstallAsync(new InstallRequest(Vlc));

        Assert.Equal(1, com.Calls);
        Assert.Equal(expectsCli, commands.Contains("install"));
        Assert.Equal(expectsCli, result.IsSuccess);
    }

    [Theory]
    [InlineData(false, false, null)] // preferência desligada
    [InlineData(true, true, null)] // pinget escolhido
    [InlineData(true, false, "--foo")] // argumentos que só a CLI cumpre
    public async Task SkipsComWhenNotSelected(bool preferCom, bool pinget, string? customArguments)
    {
        var (orchestrator, _) = Build();
        var com = new FakeComInstaller(new ComOperationOutcome(OperationResult.Ok(), true));
        orchestrator.ComInstaller = com;
        orchestrator.PreferCom = () => preferCom;
        orchestrator.PreferPinget = () => pinget;

        await orchestrator.InstallAsync(new InstallRequest(Vlc, CustomArguments: customArguments));

        Assert.Equal(0, com.Calls);
    }

    [Fact]
    public async Task QueryFailureFallsBackToCli()
    {
        var (orchestrator, commands) = Build();
        orchestrator.ComCatalog = new BrokenCatalog();

        var result = await orchestrator.GetUpgradesAsync();

        Assert.True(result.IsSuccess, result.Message);
        Assert.Contains("upgrade", commands);
    }

    [Theory]
    [InlineData("vlc", 1)]
    [InlineData("--foo", 0)] // entrada inválida: a COM não é consultada
    public async Task SearchFallsBackToComWhenTheCliFails(string query, int expectedComCalls)
    {
        var (orchestrator, _) = Build(exitCode: 1);
        var com = new HungCatalog(ignoresCancellation: false);
        orchestrator.ComCatalog = com;
        orchestrator.ComQueryTimeout = TimeSpan.FromMilliseconds(50);

        Assert.False((await orchestrator.SearchAsync(query)).IsSuccess);

        Assert.Equal(expectedComCalls, com.Calls);
    }

    [Fact]
    public async Task SearchUsesTheCliAndDoesNotTouchCom()
    {
        var (orchestrator, commands) = Build();
        var com = new HungCatalog(ignoresCancellation: true);
        orchestrator.ComCatalog = com;

        Assert.True((await orchestrator.SearchAsync("vlc", 1000)).IsSuccess);

        Assert.Equal(["search"], commands);
        Assert.Equal(0, com.Calls);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)] // "Reinstalar" força mesmo com o pacote presente
    public async Task InstalledPackageIsOnlyInstalledAgainWhenForced(bool force, int expected)
    {
        var (orchestrator, _) = Build();
        var com = new FakeComInstaller(new ComOperationOutcome(OperationResult.Ok(), true));
        orchestrator.ComInstaller = com;
        orchestrator.InstalledSnapshot.Store([new InstalledPackage(Vlc, "VLC", "3.0")]);

        await orchestrator.InstallAsync(new InstallRequest(Vlc, Force: force));

        Assert.Equal(expected, com.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // chamada nativa que ignora o cancelamento
    public async Task HungComFallsBackToCliAndIsNotRepeatedRightAway(bool ignoresCancellation)
    {
        var (orchestrator, commands) = Build();
        var hung = new HungCatalog(ignoresCancellation);
        orchestrator.ComCatalog = hung;
        Assert.True(orchestrator.ComQueryTimeout <= WinProvision.Orchestration.MultiProviderOrchestrator.DefaultProviderTimeout / 2);
        orchestrator.ComQueryTimeout = TimeSpan.FromMilliseconds(50);

        Assert.True((await orchestrator.GetUpgradesAsync()).IsSuccess);
        Assert.True((await orchestrator.GetUpgradesAsync()).IsSuccess);

        Assert.Equal(1, hung.Calls);
        Assert.Equal(2, commands.Count(command => command == "upgrade"));
    }

    [Fact]
    public async Task CancelledQueryDoesNotFallBackToCli()
    {
        var (orchestrator, commands) = Build();
        orchestrator.ComCatalog = new HungCatalog(ignoresCancellation: true);
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => orchestrator.GetUpgradesAsync(false, stop.Token));

        Assert.Empty(commands);
    }

    private sealed class HungCatalog(bool ignoresCancellation) : IWinGetComCatalog
    {
        public int Calls { get; private set; }

        private async Task<IReadOnlyList<T>> HangAsync<T>(CancellationToken cancellationToken)
        {
            Calls++;
            await Task.Delay(Timeout.Infinite, ignoresCancellation ? CancellationToken.None : cancellationToken);
            return [];
        }

        public Task<IReadOnlyList<InstallerTraits>> GetInstallerTraitsAsync(string packageId, string? version,
            PackageScope scope, CancellationToken cancellationToken) => HangAsync<InstallerTraits>(cancellationToken);

        public Task<IReadOnlyList<PackageSearchResult>> SearchAsync(string query, int limit, CancellationToken cancellationToken) =>
            HangAsync<PackageSearchResult>(cancellationToken);

        public Task<IReadOnlyList<InstalledPackage>> ListInstalledAsync(CancellationToken cancellationToken) =>
            HangAsync<InstalledPackage>(cancellationToken);

        public Task<IReadOnlyList<InstalledPackage>> ListUpgradesAsync(bool includeUnknown, CancellationToken cancellationToken) =>
            HangAsync<InstalledPackage>(cancellationToken);
    }

    [Fact]
    public void RequestSurvivesTheElevationBoundaryAndRejectsBadInput()
    {
        var request = new ComOperationRequest(ComAction.Upgrade, "Notepad++.Notepad++", "8.0", PackageScope.Machine);

        Assert.Equal(request, ElevatedComProtocol.Decode(ElevatedComProtocol.Encode(request)));
        Assert.Null(ElevatedComProtocol.Decode(ElevatedComProtocol.Encode(request with { PackageId = "a & calc" })));
        Assert.Null(ElevatedComProtocol.Decode(ElevatedComProtocol.Encode(request with { InstallLocation = "relativo" })));
        Assert.Null(ElevatedComProtocol.Decode("não é base64"));
    }

    [Fact]
    public async Task WorkerRefusesToRunWithoutElevation()
    {
        var arguments = new[] { ElevatedComProtocol.Encode(new(ComAction.Install, "A.B")), Guid.NewGuid().ToString("N") };

        Assert.Equal(2, await ElevatedComWorker.RunAsync(arguments, new FakeEngine(), isElevated: false, TextWriter.Null));
    }

    [Theory]
    [InlineData(true, true, false)] // resposta completa
    [InlineData(true, false, false)] // worker caiu depois de pronto: estado desconhecido
    [InlineData(false, false, true)] // nem iniciou: pode usar a CLI
    public async Task ElevatedOutcomeNeverRepeatsAfterTheWorkerIsReady(bool ready, bool answered, bool canFallback)
    {
        var runner = new FakeProcessRunner(options =>
        {
            if (ready)
                options.OnStandardOutput!(ElevatedComProtocol.ReadyMarker);
            if (answered)
                options.OnStandardOutput!(ElevatedComProtocol.Format(new(Result: OperationResult.Ok(), InstallerStarted: true)));
            return new ProcessRunResult(answered ? 0 : 1, string.Empty, string.Empty, TimedOut: false);
        });
        var installer = new WinGetComInstaller(new FakeEngine(), new PassThroughElevation(), runner,
            () => false, () => @"C:\x\winprovision.exe");

        var outcome = await installer.ExecuteAsync(new(ComAction.Install, "A.B"), needsElevation: true, null, default);

        Assert.Equal(canFallback, outcome.CanFallback);
        Assert.Equal(answered, outcome.Result.IsSuccess);
    }

    [Fact]
    public async Task RefusedElevationOfTheWorkerDoesNotFallBackToTheCli()
    {
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(ElevatorCommandLine.ErrorExitCode, "", "", TimedOut: false));
        var installer = new WinGetComInstaller(new FakeEngine(), new PassThroughElevation(), runner,
            () => false, () => @"C:\" + ElevatorCommandLine.ExecutableName);

        var outcome = await installer.ExecuteAsync(new ComOperationRequest(ComAction.Install, "Contoso.App"), true, null, CancellationToken.None);

        Assert.Equal(OperationStatus.RequiresElevation, outcome.Result.Status);
        Assert.False(outcome.CanFallback);
    }

    private sealed class FakeComInstaller(ComOperationOutcome outcome) : IWinGetComInstaller
    {
        public int Calls { get; private set; }
        public bool Elevated { get; private set; }

        public Task<ComOperationOutcome> ExecuteAsync(ComOperationRequest request, bool needsElevation,
            IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
        {
            Calls++;
            Elevated = needsElevation;
            return Task.FromResult(outcome);
        }
    }

    [Theory]
    [InlineData(ManifestElevation.Required, false, PackageScope.User, true)]
    [InlineData(ManifestElevation.ElevatesSelf, false, PackageScope.Default, true)]
    [InlineData(ManifestElevation.ElevatesSelf, false, PackageScope.User, false)]
    [InlineData(ManifestElevation.Unspecified, true, PackageScope.Default, true)]
    [InlineData(ManifestElevation.Unspecified, false, PackageScope.Default, false)]
    [InlineData(ManifestElevation.Prohibited, true, PackageScope.Default, false)]
    public void ManifestDecidesPreElevation(ManifestElevation elevation, bool machine, PackageScope scope, bool expected) =>
        Assert.Equal(expected, new InstallerTraits(elevation, machine).NeedsElevation(scope));

    [Fact]
    public async Task InstallerThatElevatesItselfStartsElevated()
    {
        var (orchestrator, _) = Build();
        var com = new FakeComInstaller(new ComOperationOutcome(OperationResult.Ok(), true));
        orchestrator.ComInstaller = com;
        orchestrator.ComCatalog = new TraitsCatalog(new(ManifestElevation.ElevatesSelf, MachineScope: false));

        await orchestrator.InstallAsync(new InstallRequest(Vlc));

        Assert.True(com.Elevated);
    }

    private sealed class TraitsCatalog(InstallerTraits traits) : IWinGetComCatalog
    {
        public Task<IReadOnlyList<InstallerTraits>> GetInstallerTraitsAsync(string packageId, string? version,
            PackageScope scope, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<InstallerTraits>>([traits]);

        public Task<IReadOnlyList<PackageSearchResult>> SearchAsync(string query, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PackageSearchResult>>([]);

        public Task<IReadOnlyList<InstalledPackage>> ListInstalledAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<InstalledPackage>>([]);

        public Task<IReadOnlyList<InstalledPackage>> ListUpgradesAsync(bool includeUnknown, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<InstalledPackage>>([]);
    }

    private sealed class BrokenCatalog : IWinGetComCatalog
    {
        public Task<IReadOnlyList<InstallerTraits>> GetInstallerTraitsAsync(string packageId, string? version,
            PackageScope scope, CancellationToken cancellationToken) => throw new InvalidOperationException("sem COM");

        public Task<IReadOnlyList<PackageSearchResult>> SearchAsync(string query, int limit, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("sem COM");

        public Task<IReadOnlyList<InstalledPackage>> ListInstalledAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("sem COM");

        public Task<IReadOnlyList<InstalledPackage>> ListUpgradesAsync(bool includeUnknown, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("sem COM");
    }

    private sealed class FakeEngine : IWinGetComEngine
    {
        public Task<ComOperationOutcome> ExecuteAsync(ComOperationRequest request, IProgress<OperationProgress>? progress,
            CancellationToken cancellationToken) => throw new InvalidOperationException("não deveria executar");
    }

    private sealed class PassThroughElevation : IElevationService
    {
        public Task<OperationResult<ElevatedCommand>> PrepareAsync(string fileName, IReadOnlyList<string> arguments,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(new ElevatedCommand(fileName, arguments)));
    }
}
