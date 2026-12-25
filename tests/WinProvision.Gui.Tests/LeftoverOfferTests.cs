using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Gui.Features.History;
using WinProvision.Gui.Shared;
using WinProvision.Gui.Shared.Models;
using WinProvision.Orchestration;
using WinProvision.Platform.Leftovers;
using Xunit;

namespace WinProvision.Gui.Tests;

/// <summary>Toda desinstalação da interface oferece a limpeza, menos a que é seguida de uma instalação.</summary>
public sealed class LeftoverOfferTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
    private readonly List<string> _steps = [];

    public void Dispose() => File.Delete(_path);

    [Theory]
    [InlineData("uninstall", false, "foto 1.0|uninstall|espera|oferta")]
    [InlineData("install", true, "foto 2.0|uninstall|espera|oferta")]
    [InlineData("upgrade", true, "uninstall|install")]
    [InlineData("uninstall", true, "install")]
    public async Task HistoryOffersTheCleanup(string action, bool revert, string expected)
    {
        using var orchestrator = Orchestrator();
        var actions = new OperationActions(orchestrator) { Leftovers = Cleanup() };
        var entry = new OperationHistoryEntry(DateTimeOffset.UtcNow, action, "fake", "a", OperationStatus.Success, OperationErrorCode.None, null)
        {
            Name = "A",
            VersionBefore = "1.0",
            VersionAfter = "2.0",
        };

        await (revert ? actions.RevertAsync(entry) : actions.ReRunAsync(entry));

        Assert.Equal(expected, string.Join('|', _steps));
    }

    [Fact]
    public async Task APageRefreshesBeforeOfferingTheCleanup()
    {
        var row = new PackageRow(new PackageIdentity("fake", "a"), "A", "1.0");

        await Cleanup().UninstallAsync([row],
            () =>
            {
                _steps.Add("uninstall");
                return Task.FromResult<IReadOnlyList<PackageOperationOutcome>>([new(row, OperationResult.Ok())]);
            },
            _ =>
            {
                _steps.Add("página");
                return Task.CompletedTask;
            });

        Assert.Equal(["foto 1.0", "uninstall", "página", "espera", "oferta"], _steps);
    }

    private MultiProviderOrchestrator Orchestrator()
    {
        var registry = new ProviderRegistry();
        registry.Register("fake", () => new RecordingProvider(_steps));
        return new MultiProviderOrchestrator(registry);
    }

    private LeftoverCleanup Cleanup() => new(
        new FakeLeftovers(new PendingLeftoverStore(_path), _steps),
        (_, _) =>
        {
            _steps.Add("oferta");
            return Task.FromResult<IReadOnlyList<Leftover>?>([]);
        },
        _ => Task.CompletedTask);

    private sealed class FakeLeftovers(PendingLeftoverStore pending, List<string> steps) : ILeftoverService
    {
        public PendingLeftoverStore Pending => pending;

        public bool CanResume(PendingLeftover entry) => true;

        public Task<LeftoverSnapshot> CaptureAsync(string name, string? version, CancellationToken cancellationToken = default)
        {
            steps.Add($"foto {version}");
            return Task.FromResult(new LeftoverSnapshot(name, null, [new(LeftoverKind.Folder, @"C:\Data\A", false, "")]));
        }

        public Task WaitForUninstallerAsync(LeftoverSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            steps.Add("espera");
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<Leftover>> ScanAsync(LeftoverSnapshot snapshot, CancellationToken cancellationToken = default) =>
            Task.FromResult(snapshot.Items);

        public Task<IReadOnlyList<LeftoverRemoval>> RemoveAsync(LeftoverSnapshot snapshot, IReadOnlyList<Leftover> chosen,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class RecordingProvider(List<string> steps) : IPackageProvider
    {
        public string ProviderId => "fake";

        public Task<OperationResult> InstallAsync(InstallRequest request, IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default) => Record("install");

        public Task<OperationResult> UpgradeAsync(InstallRequest request, IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default) => Record("upgrade");

        public Task<OperationResult> UninstallAsync(UninstallRequest request, IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default) => Record("uninstall");

        public Task<OperationResult<bool>> CheckHealthAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OperationResult<IReadOnlyList<PackageSearchResult>>> SearchAsync(string query, int limit = 25,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetInstalledAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetUpgradesAsync(bool includeUnknown = false,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        private Task<OperationResult> Record(string step)
        {
            steps.Add(step);
            return Task.FromResult(OperationResult.Ok());
        }
    }
}
