using Xunit;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Core.Storage;
using WinProvision.Gui.Features.Installed;
using WinProvision.Gui.Features.Updates;
using WinProvision.Gui.Shared.Models;
using WinProvision.Orchestration;
using WinProvision.Platform.Icons;

namespace WinProvision.Gui.Tests;

public sealed class OperationQueueTests
{
    [Fact]
    public async Task Queue_respects_the_limit_the_order_and_run_now()
    {
        var provider = new GatedProvider();
        var registry = new ProviderRegistry();
        registry.Register("fake", () => provider);
        using var orchestrator = new MultiProviderOrchestrator(registry);
        var runs = new List<OperationRun>();
        orchestrator.OperationStarted += runs.Add;

        var tasks = new[] { "a", "b", "c", "d" }
            .Select(id => orchestrator.InstallAsync(new InstallRequest(new PackageIdentity("fake", id))))
            .ToList();
        await provider.WaitForAsync(1);
        Assert.Equal(["a"], provider.Started);

        orchestrator.RunNext(runs[3]);
        orchestrator.RunNow(runs[2]);
        await provider.WaitForAsync(2);
        Assert.Equal(["a", "c"], provider.Started);

        provider.Finish("a");
        provider.Finish("c");
        await provider.WaitForAsync(3);
        Assert.Equal("d", provider.Started[2]);

        runs[1].Cancel();
        provider.Finish("d");
        var results = await Task.WhenAll(tasks);
        Assert.Equal(OperationStatus.Cancelled, results[1].Status);
        Assert.Equal(3, provider.Started.Count);
    }

    [Fact]
    public async Task A_selection_enters_the_queue_at_once_and_marks_only_what_is_running()
    {
        var provider = new GatedProvider();
        var registry = new ProviderRegistry();
        registry.Register("fake", () => provider);
        using var orchestrator = new MultiProviderOrchestrator(registry) { MaxParallelOperations = 2 };
        var runs = new List<OperationRun>();
        orchestrator.OperationStarted += runs.Add;
        var service = new UpdatesPackagesService(orchestrator,
            new IgnoredUpdatesStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))), new BoundedIconCache(Path.GetTempPath()));
        var rows = new[] { "a", "b", "c" }.Select(id => new PackageRow(new PackageIdentity("fake", id), id, "1.0", "2.0")).ToList();

        var batch = service.UpgradeAsync(rows, CancellationToken.None);
        Assert.Equal(3, runs.Count);
        await provider.WaitForAsync(2);
        Assert.Equal(["a", "b"], provider.Started.Order());
        Assert.Equal(PackageRowState.Queued, rows[2].State);

        runs[2].Cancel();
        provider.Finish("b");
        provider.Finish("a");
        var outcomes = await batch;

        Assert.Equal(["a", "b", "c"], outcomes.Select(outcome => outcome.Package.Id));
        Assert.Equal(OperationStatus.Cancelled, outcomes[2].Result.Status);
        Assert.All(outcomes, outcome => Assert.False(outcome.IsFailure));
        Assert.All(rows, row => Assert.Equal(PackageRowState.Idle, row.State));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task The_installed_list_reloads_once_when_the_last_operation_ends(bool pageReloadsItself, int expected)
    {
        var provider = new GatedProvider();
        var registry = new ProviderRegistry();
        registry.Register("fake", () => provider);
        using var orchestrator = new MultiProviderOrchestrator(registry) { MaxParallelOperations = 2 };
        var reloads = 0;
        orchestrator.OperationStarted += new InstalledListRefresher(() => reloads++, () => pageReloadsItself).Track;

        var first = orchestrator.UpgradeAsync(new InstallRequest(new PackageIdentity("fake", "a")));
        var second = orchestrator.InstallAsync(new InstallRequest(new PackageIdentity("fake", "b")));
        await provider.WaitForAsync(2);
        provider.Finish("a");
        await first;
        Assert.Equal(0, reloads);
        provider.Finish("b");
        await second;

        Assert.Equal(expected, reloads);
    }

    private sealed class GatedProvider : IPackageProvider
    {
        private readonly Dictionary<string, TaskCompletionSource<OperationResult>> _gates = [];
        private readonly Lock _lock = new();

        public string ProviderId => "fake";

        public List<string> Started { get; } = [];

        public async Task WaitForAsync(int count)
        {
            for (var i = 0; i < 500; i++)
            {
                lock (_lock)
                {
                    if (Started.Count >= count)
                        return;
                }

                await Task.Delay(10);
            }

            Assert.Fail($"Esperava {count} operações iniciadas.");
        }

        public void Finish(string id) => _gates[id].SetResult(OperationResult.Ok());

        public Task<OperationResult> InstallAsync(InstallRequest request, IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            var gate = new TaskCompletionSource<OperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lock)
            {
                _gates[request.Identity.PackageId] = gate;
                Started.Add(request.Identity.PackageId);
            }

            return gate.Task;
        }

        public Task<OperationResult<bool>> CheckHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(true));

        public Task<OperationResult<IReadOnlyList<PackageSearchResult>>> SearchAsync(string query, int limit = 25,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetInstalledAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetUpgradesAsync(bool includeUnknown = false,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OperationResult> UpgradeAsync(InstallRequest request, IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default) => InstallAsync(request, progress, cancellationToken);

        public Task<OperationResult> UninstallAsync(UninstallRequest request, IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
