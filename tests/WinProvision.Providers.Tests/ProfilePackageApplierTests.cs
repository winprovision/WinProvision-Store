using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Orchestration;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class ProfilePackageApplierTests
{
    private static readonly PackageApplyItem WinGetItem = new("winget", "jqlang.jq", null, PackageScope.Default);

    [Fact]
    public async Task WinGetIsBootstrappedOnceBeforeInstalling()
    {
        var ensured = 0;
        var (applier, provider) = Build(_ => { ensured++; return OperationResult.Ok(); });

        Assert.True((await applier.InstallAsync(WinGetItem)).IsSuccess);
        Assert.True((await applier.InstallAsync(WinGetItem)).IsSuccess);

        Assert.Equal(1, ensured);
        Assert.Equal(2, provider.Installs);
    }

    [Fact]
    public async Task BootstrapIsRetriedUntilWinGetIsReady()
    {
        var ensured = 0;
        var (applier, provider) = Build(_ => ++ensured < 3 ? Unavailable() : OperationResult.Ok());

        Assert.True((await applier.InstallAsync(WinGetItem)).IsSuccess);
        Assert.Equal(3, ensured);
        Assert.Equal(1, provider.Installs);
    }

    [Fact]
    public async Task PersistentUnavailabilityFailsClearlyWithoutInstalling()
    {
        var ensured = 0;
        var (applier, provider) = Build(_ => { ensured++; return Unavailable(); });

        var first = await applier.InstallAsync(WinGetItem);
        var second = await applier.InstallAsync(WinGetItem);

        Assert.Equal(OperationErrorCode.ProviderUnavailable, first.ErrorCode);
        Assert.Contains("continua indisponível", first.Message);
        Assert.Equal(first, second);
        Assert.Equal(ProfilePackageApplier.WinGetAttempts, ensured);
        Assert.Equal(0, provider.Installs);
    }

    [Fact]
    public async Task ChocolateyAndStoreAreBootstrappedOncePerProvider()
    {
        var chocoEnsured = 0;
        var storeEnsured = 0;
        var choco = new CountingProvider(ProfilePackageApplier.ProviderIdFor("choco")!);
        var store = new CountingProvider(ProfilePackageApplier.ProviderIdFor("msstore")!);
        var registry = new ProviderRegistry();
        registry.Register(choco.ProviderId, () => choco);
        registry.Register(store.ProviderId, () => store);

        var applier = new ProfilePackageApplier(
            new MultiProviderOrchestrator(registry),
            new Dictionary<string, Func<IProgress<OperationProgress>?, CancellationToken, Task<OperationResult>>>
            {
                [choco.ProviderId] = (_, _) => { chocoEnsured++; return Task.FromResult(OperationResult.Ok()); },
                [store.ProviderId] = (_, _) => { storeEnsured++; return Task.FromResult(OperationResult.Ok()); },
            },
            retryDelay: TimeSpan.Zero);

        var chocoItem = new PackageApplyItem("choco", "7zip", null, PackageScope.Default);
        var storeItem = new PackageApplyItem("msstore", "9WZDNCRFJ3TJ", null, PackageScope.Default);

        Assert.True((await applier.InstallAsync(chocoItem)).IsSuccess);
        Assert.True((await applier.InstallAsync(chocoItem)).IsSuccess);
        Assert.True((await applier.InstallAsync(storeItem)).IsSuccess);

        Assert.Equal(1, chocoEnsured);
        Assert.Equal(1, storeEnsured);
        Assert.Equal(2, choco.Installs);
        Assert.Equal(1, store.Installs);
    }

    [Fact]
    public async Task FlakyNetworkAtStartupWaitsAndSucceeds()
    {
        var checks = 0;
        var ensured = 0;
        var provider = new CountingProvider();
        var registry = new ProviderRegistry();
        registry.Register(provider.ProviderId, () => provider);

        var applier = new ProfilePackageApplier(
            new MultiProviderOrchestrator(registry),
            new Dictionary<string, Func<IProgress<OperationProgress>?, CancellationToken, Task<OperationResult>>>
            {
                [provider.ProviderId] = (_, _) => { ensured++; return Task.FromResult(OperationResult.Ok()); },
            },
            checkNetwork: _ => Task.FromResult(++checks >= 3),
            retryDelay: TimeSpan.Zero);

        Assert.True((await applier.InstallAsync(WinGetItem)).IsSuccess);
        Assert.Equal(3, checks);
        Assert.Equal(1, ensured);
        Assert.Equal(1, provider.Installs);
    }

    [Fact]
    public async Task PersistentOfflineSkipsBootstrapAndCachesDecision()
    {
        var checks = 0;
        var ensured = 0;
        var provider = new CountingProvider();
        var registry = new ProviderRegistry();
        registry.Register(provider.ProviderId, () => provider);

        var applier = new ProfilePackageApplier(
            new MultiProviderOrchestrator(registry),
            new Dictionary<string, Func<IProgress<OperationProgress>?, CancellationToken, Task<OperationResult>>>
            {
                [provider.ProviderId] = (_, _) => { ensured++; return Task.FromResult(OperationResult.Ok()); },
            },
            checkNetwork: _ => { checks++; return Task.FromResult(false); },
            retryDelay: TimeSpan.Zero);

        var first = await applier.InstallAsync(WinGetItem);
        var second = await applier.InstallAsync(WinGetItem);

        Assert.Equal(OperationErrorCode.NetworkUnavailable, first.ErrorCode);
        Assert.Equal(first, second);
        Assert.Equal(ProfilePackageApplier.NetworkAttempts, checks);
        Assert.Equal(0, ensured);
        Assert.Equal(0, provider.Installs);
    }

    [Fact]
    public async Task TransientInstallNetworkErrorIsRetriedOnce()
    {
        var provider = new CountingProvider { FailFirstWith = OperationErrorCode.NetworkUnavailable };
        var registry = new ProviderRegistry();
        registry.Register(provider.ProviderId, () => provider);

        var applier = new ProfilePackageApplier(
            new MultiProviderOrchestrator(registry),
            bootstrappers: null,
            retryDelay: TimeSpan.Zero);

        var result = await applier.InstallAsync(WinGetItem);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, provider.Installs);
    }

    private static OperationResult Unavailable() =>
        OperationResult.Fail(OperationErrorCode.ProviderUnavailable, "sem winget.");

    private static (ProfilePackageApplier, CountingProvider) Build(Func<int, OperationResult> ensure)
    {
        var provider = new CountingProvider();
        var registry = new ProviderRegistry();
        registry.Register(provider.ProviderId, () => provider);
        var applier = new ProfilePackageApplier(new MultiProviderOrchestrator(registry),
            (_, _) => Task.FromResult(ensure(0)), TimeSpan.Zero);
        return (applier, provider);
    }

    private sealed class CountingProvider(string? providerId = null) : IPackageProvider
    {
        public string ProviderId { get; } = providerId ?? ProfilePackageApplier.ProviderIdFor("winget")!;

        public int Installs { get; private set; }

        public OperationErrorCode? FailFirstWith { get; init; }

        public Task<OperationResult> InstallAsync(InstallRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Installs++;
            if (Installs == 1 && FailFirstWith is { } code)
                return Task.FromResult(OperationResult.Fail(code, "oscilação de rede."));
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult<bool>> CheckHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(true));

        public Task<OperationResult<IReadOnlyList<PackageSearchResult>>> SearchAsync(string query, int limit = 25, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetInstalledAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok<IReadOnlyList<InstalledPackage>>([]));

        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetUpgradesAsync(bool includeUnknown = false, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<OperationResult> UpgradeAsync(InstallRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<OperationResult> UninstallAsync(UninstallRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
