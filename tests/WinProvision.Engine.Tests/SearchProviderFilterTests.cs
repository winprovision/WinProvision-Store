using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Orchestration;
using Xunit;

namespace WinProvision.Engine.Tests;

public sealed class SearchProviderFilterTests
{
    [Fact]
    public void EnabledProviderIdsRespectsIsProviderEnabledAndPriorityOrder()
    {
        var registry = new ProviderRegistry();
        var winget = new FakeSearchProvider(ProviderIds.WinGet);
        var msstore = new FakeSearchProvider(ProviderIds.MicrosoftStore);
        var choco = new FakeSearchProvider(ProviderIds.Chocolatey);
        var custom = new FakeSearchProvider("custom");

        registry.Register(custom.ProviderId, () => custom);
        registry.Register(choco.ProviderId, () => choco);
        registry.Register(msstore.ProviderId, () => msstore);
        registry.Register(winget.ProviderId, () => winget);

        using var orchestrator = new MultiProviderOrchestrator(registry)
        {
            IsProviderEnabled = id => !string.Equals(id, ProviderIds.MicrosoftStore, StringComparison.OrdinalIgnoreCase),
        };

        var enabled = orchestrator.EnabledProviderIds();

        Assert.Equal([ProviderIds.WinGet, ProviderIds.Chocolatey, "custom"], enabled);
    }

    [Fact]
    public async Task SearchStreamWithProviderFilterQueriesOnlySelectedProviders()
    {
        var registry = new ProviderRegistry();
        var winget = new FakeSearchProvider(ProviderIds.WinGet);
        var msstore = new FakeSearchProvider(ProviderIds.MicrosoftStore);
        var choco = new FakeSearchProvider(ProviderIds.Chocolatey);

        registry.Register(winget.ProviderId, () => winget);
        registry.Register(msstore.ProviderId, () => msstore);
        registry.Register(choco.ProviderId, () => choco);

        using var orchestrator = new MultiProviderOrchestrator(registry);

        var batches = new List<AggregatedResult<PackageSearchResult>>();
        await foreach (var batch in orchestrator.SearchStreamAsync(
            "git",
            providerFilter: ["CHOCOLATEY", ProviderIds.WinGet]))
        {
            batches.Add(batch);
        }

        Assert.Equal(2, batches.Count);
        Assert.Equal(1, winget.SearchCalls);
        Assert.Equal(0, msstore.SearchCalls);
        Assert.Equal(1, choco.SearchCalls);
        Assert.Equal([ProviderIds.WinGet, ProviderIds.Chocolatey],
            batches.Select(b => Assert.Single(b.Items).Identity.ProviderId).OrderBy(MultiProviderOrchestrator.SearchRank));
    }

    [Fact]
    public async Task SearchStreamWithEmptyFilterQueriesNoProviders()
    {
        var registry = new ProviderRegistry();
        var winget = new FakeSearchProvider(ProviderIds.WinGet);
        var choco = new FakeSearchProvider(ProviderIds.Chocolatey);

        registry.Register(winget.ProviderId, () => winget);
        registry.Register(choco.ProviderId, () => choco);

        using var orchestrator = new MultiProviderOrchestrator(registry);

        var batches = new List<AggregatedResult<PackageSearchResult>>();
        await foreach (var batch in orchestrator.SearchStreamAsync("git", providerFilter: []))
            batches.Add(batch);

        Assert.Empty(batches);
        Assert.Equal(0, winget.SearchCalls);
        Assert.Equal(0, choco.SearchCalls);
    }

    [Fact]
    public async Task SearchStreamWithNullFilterQueriesAllEnabledProviders()
    {
        var registry = new ProviderRegistry();
        var winget = new FakeSearchProvider(ProviderIds.WinGet);
        var msstore = new FakeSearchProvider(ProviderIds.MicrosoftStore);
        var choco = new FakeSearchProvider(ProviderIds.Chocolatey);

        registry.Register(winget.ProviderId, () => winget);
        registry.Register(msstore.ProviderId, () => msstore);
        registry.Register(choco.ProviderId, () => choco);

        using var orchestrator = new MultiProviderOrchestrator(registry)
        {
            IsProviderEnabled = id => !string.Equals(id, ProviderIds.Chocolatey, StringComparison.OrdinalIgnoreCase),
        };

        var batches = new List<AggregatedResult<PackageSearchResult>>();
        await foreach (var batch in orchestrator.SearchStreamAsync("git", providerFilter: null))
            batches.Add(batch);

        Assert.Equal(2, batches.Count);
        Assert.Equal(1, winget.SearchCalls);
        Assert.Equal(1, msstore.SearchCalls);
        Assert.Equal(0, choco.SearchCalls);
    }

    private sealed class FakeSearchProvider(string providerId) : IPackageProvider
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
                [new PackageSearchResult(new PackageIdentity(ProviderId, $"pkg.{ProviderId}"), ProviderId, "1.0")];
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
