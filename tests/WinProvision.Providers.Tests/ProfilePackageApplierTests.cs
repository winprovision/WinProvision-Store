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

    private sealed class CountingProvider : IPackageProvider
    {
        public string ProviderId => ProfilePackageApplier.ProviderIdFor("winget")!;

        public int Installs { get; private set; }

        public Task<OperationResult> InstallAsync(InstallRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Installs++;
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
