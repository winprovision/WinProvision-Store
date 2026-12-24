using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Gui.Features.Discover;
using WinProvision.Orchestration;
using WinProvision.Platform.Icons;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class DiscoverSourceFilterTests : IDisposable
{
    private readonly string _iconRoot = Path.Combine(Path.GetTempPath(), "wp-discover-filter-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_iconRoot))
            Directory.Delete(_iconRoot, recursive: true);
    }

    [Fact]
    public void GetAvailableProvidersReturnsEnabledProvidersInPriorityOrder()
    {
        var registry = new ProviderRegistry();
        var choco = new FakeProvider(ProviderIds.Chocolatey);
        var msstore = new FakeProvider(ProviderIds.MicrosoftStore);
        var winget = new FakeProvider(ProviderIds.WinGet);
        registry.Register(choco.ProviderId, () => choco);
        registry.Register(msstore.ProviderId, () => msstore);
        registry.Register(winget.ProviderId, () => winget);

        using var orchestrator = new MultiProviderOrchestrator(registry)
        {
            IsProviderEnabled = id => !string.Equals(id, ProviderIds.MicrosoftStore, StringComparison.OrdinalIgnoreCase),
        };
        var service = new DiscoverPackagesService(orchestrator, new BoundedIconCache(_iconRoot));

        var available = service.GetAvailableProviders();

        Assert.Equal([ProviderIds.WinGet, ProviderIds.Chocolatey], available);
    }

    [Fact]
    public async Task SelectedProvidersFiltersSearchAndSkipsUncheckedProviders()
    {
        var registry = new ProviderRegistry();
        var winget = new FakeProvider(ProviderIds.WinGet);
        var msstore = new FakeProvider(ProviderIds.MicrosoftStore);
        var choco = new FakeProvider(ProviderIds.Chocolatey);
        registry.Register(winget.ProviderId, () => winget);
        registry.Register(msstore.ProviderId, () => msstore);
        registry.Register(choco.ProviderId, () => choco);

        using var orchestrator = new MultiProviderOrchestrator(registry);
        var service = new DiscoverPackagesService(orchestrator, new BoundedIconCache(_iconRoot))
        {
            SelectedProviders = [ProviderIds.Chocolatey],
        };

        var rows = await service.SearchAsync("git", CancellationToken.None);

        var row = Assert.Single(rows);
        Assert.Equal(ProviderIds.Chocolatey, row.Source.ProviderId);
        Assert.Equal(0, winget.SearchCalls);
        Assert.Equal(0, msstore.SearchCalls);
        Assert.Equal(1, choco.SearchCalls);
    }

    [Fact]
    public async Task EmptySelectedProvidersReturnsEmptyWithoutQueryingProviders()
    {
        var registry = new ProviderRegistry();
        var winget = new FakeProvider(ProviderIds.WinGet);
        var choco = new FakeProvider(ProviderIds.Chocolatey);
        registry.Register(winget.ProviderId, () => winget);
        registry.Register(choco.ProviderId, () => choco);

        using var orchestrator = new MultiProviderOrchestrator(registry);
        var service = new DiscoverPackagesService(orchestrator, new BoundedIconCache(_iconRoot))
        {
            SelectedProviders = [],
        };

        var rows = await service.SearchAsync("git", CancellationToken.None);

        Assert.Empty(rows);
        Assert.Equal(0, winget.SearchCalls);
        Assert.Equal(0, choco.SearchCalls);
    }

    private sealed class FakeProvider(string providerId) : IPackageProvider
    {
        public string ProviderId { get; } = providerId;

        public int SearchCalls { get; private set; }

        public Task<OperationResult<bool>> CheckHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(true));

        public Task<OperationResult<IReadOnlyList<PackageSearchResult>>> SearchAsync(
            string query,
            int limit = 25,
            CancellationToken cancellationToken = default)
        {
            SearchCalls++;
            IReadOnlyList<PackageSearchResult> items =
                [new PackageSearchResult(new PackageIdentity(ProviderId, $"pkg.{ProviderId}", ProviderId), ProviderId, "1.0")];
            return Task.FromResult(OperationResults.Ok(items));
        }

        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetInstalledAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok<IReadOnlyList<InstalledPackage>>([]));

        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetUpgradesAsync(
            bool includeUnknown = false,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok<IReadOnlyList<InstalledPackage>>([]));

        public Task<OperationResult> InstallAsync(
            InstallRequest request,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult.Ok());

        public Task<OperationResult> UpgradeAsync(
            InstallRequest request,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult.Ok());

        public Task<OperationResult> UninstallAsync(
            UninstallRequest request,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult.Ok());
    }
}
