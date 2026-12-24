using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Orchestration;
using Xunit;

namespace WinProvision.Engine.Tests;

public sealed class StuckUpgradeStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "wp-stuck-" + Guid.NewGuid().ToString("N"));
    private string StorePath => Path.Combine(_directory, "stuck-upgrades.json");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void SuppressesOnlyAfterThresholdAttempts()
    {
        var id = new PackageIdentity("winget", "Acme.App");
        var store = new StuckUpgradeStore(StorePath);

        store.RecordUpgradeSuccess(id, "1.0.0", "2.0.0");
        Assert.False(store.IsSuppressed(id, "1.0.0", "2.0.0"));
        Assert.Empty(store.Suppressed);

        store.RecordUpgradeSuccess(id, "1.0.0", "2.0.0");
        Assert.False(store.IsSuppressed(id, "1.0.0", "2.0.0"));
        Assert.Empty(store.Suppressed);

        store.RecordUpgradeSuccess(id, "1.0.0", "2.0.0");
        Assert.True(store.IsSuppressed(id, "1.0.0", "2.0.0"));
        var entry = Assert.Single(store.Suppressed);
        Assert.Equal("winget", entry.ProviderId);
        Assert.Equal("Acme.App", entry.PackageId);
        Assert.Equal("1.0.0", entry.InstalledVersion);
        Assert.Equal("2.0.0", entry.TargetVersion);
        Assert.Equal(StuckUpgradeStore.DefaultThreshold, entry.Attempts);

        // Tentativas adicionais não ultrapassam o threshold.
        store.RecordUpgradeSuccess(id, "1.0.0", "2.0.0");
        Assert.Equal(StuckUpgradeStore.DefaultThreshold, Assert.Single(store.Suppressed).Attempts);
    }

    [Fact]
    public void ThresholdIsReadPerProviderAndAppliesAtOnce()
    {
        var limit = 2;
        var store = new StuckUpgradeStore(StorePath, provider => provider == "winget" ? limit : 0);
        var winget = new PackageIdentity("winget", "Acme.App");
        var choco = new PackageIdentity("choco", "acme");
        for (var i = 0; i < 2; i++)
        {
            store.RecordUpgradeSuccess(winget, "1.0.0", "2.0.0");
            store.RecordUpgradeSuccess(choco, "1.0.0", "2.0.0");
        }

        Assert.True(store.IsSuppressed(winget, "1.0.0", "2.0.0"));
        Assert.False(store.IsSuppressed(choco, "1.0.0", "2.0.0"));
        limit = 4;
        Assert.False(store.IsSuppressed(winget, "1.0.0", "2.0.0"));
    }

    [Fact]
    public void MatchingIsCaseInsensitive()
    {
        var id = new PackageIdentity("WinGet", "Acme.App");
        var store = new StuckUpgradeStore(StorePath, threshold: 2);

        store.RecordUpgradeSuccess(id, "1.0.0-RC1", "2.0.0-BETA");
        store.RecordUpgradeSuccess(new PackageIdentity("winget", "acme.app"), "1.0.0-rc1", "2.0.0-beta");

        Assert.True(store.IsSuppressed(new PackageIdentity("WINGET", "ACME.APP"), "1.0.0-Rc1", "2.0.0-Beta"));
    }

    [Fact]
    public void VersionChangeResetsSuppressionAndRestartsCountAtOne()
    {
        var id = new PackageIdentity("winget", "Acme.App");
        var store = new StuckUpgradeStore(StorePath);

        for (var i = 0; i < 3; i++)
            store.RecordUpgradeSuccess(id, "1.0.0", "2.0.0");
        Assert.True(store.IsSuppressed(id, "1.0.0", "2.0.0"));

        // Nova versão alvo desfaz supressão e reinicia contagem em 1.
        Assert.False(store.IsSuppressed(id, "1.0.0", "2.1.0"));
        store.RecordUpgradeSuccess(id, "1.0.0", "2.1.0");
        Assert.False(store.IsSuppressed(id, "1.0.0", "2.0.0"));
        Assert.False(store.IsSuppressed(id, "1.0.0", "2.1.0"));
        Assert.Empty(store.Suppressed);

        // Mais 2 tentativas para 2.1.0 atingem 3 (não 4).
        store.RecordUpgradeSuccess(id, "1.0.0", "2.1.0");
        Assert.False(store.IsSuppressed(id, "1.0.0", "2.1.0"));
        store.RecordUpgradeSuccess(id, "1.0.0", "2.1.0");
        Assert.True(store.IsSuppressed(id, "1.0.0", "2.1.0"));

        // Mudança na versão instalada também reinicia em 1.
        store.RecordUpgradeSuccess(id, "1.5.0", "2.1.0");
        Assert.False(store.IsSuppressed(id, "1.5.0", "2.1.0"));
        Assert.Empty(store.Suppressed);
    }

    [Theory]
    [InlineData(null, "2.0.0")]
    [InlineData("", "2.0.0")]
    [InlineData("   ", "2.0.0")]
    [InlineData("1.0.0", null)]
    [InlineData("1.0.0", "")]
    [InlineData("1.0.0", "   ")]
    [InlineData("Unknown", "2.0.0")]
    [InlineData("unknown", "2.0.0")]
    [InlineData("1.0.0", "Unknown")]
    [InlineData("1.0.0", "unknown")]
    [InlineData("1.0.0", "1.0.0")]
    [InlineData("1.0.0-RC", "1.0.0-rc")]
    public void IgnoresUnknownEmptyNullOrEqualVersions(string? installed, string? target)
    {
        var id = new PackageIdentity("winget", "Acme.App");
        var store = new StuckUpgradeStore(StorePath, threshold: 1);

        var changedCount = 0;
        store.Changed += () => changedCount++;

        store.RecordUpgradeSuccess(id, installed, target);

        Assert.False(store.IsSuppressed(id, installed, target));
        Assert.Empty(store.Suppressed);
        Assert.Equal(0, changedCount);
        Assert.False(File.Exists(StorePath));
    }

    [Fact]
    public void PersistsAtomicallyBetweenInstancesAndToleratesInvalidJson()
    {
        var id = new PackageIdentity("winget", "Acme.App");
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

        var writer = new StuckUpgradeStore(StorePath, clock: () => now);
        writer.RecordUpgradeSuccess(id, "1.0.0", "2.0.0");
        writer.RecordUpgradeSuccess(id, "1.0.0", "2.0.0");
        writer.RecordUpgradeSuccess(id, "1.0.0", "2.0.0");

        // Nenhum arquivo temporário .tmp deve sobrar no diretório.
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));

        var reader = new StuckUpgradeStore(StorePath);
        Assert.True(reader.IsSuppressed(id, "1.0.0", "2.0.0"));
        var entry = Assert.Single(reader.Suppressed);
        Assert.Equal(now, entry.RecordedAt);

        // JSON corrompido não lança exceção e inicia vazio.
        File.WriteAllText(StorePath, "{ json inválido");
        var broken = new StuckUpgradeStore(StorePath);
        Assert.Empty(broken.Suppressed);
        Assert.False(broken.IsSuppressed(id, "1.0.0", "2.0.0"));
    }

    [Fact]
    public void EnforcesMaximumEntriesByRemovingOldest()
    {
        var current = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var store = new StuckUpgradeStore(StorePath, threshold: 1, clock: () => current);

        for (var i = 0; i < StuckUpgradeStore.MaximumEntries + 15; i++)
        {
            current = current.AddMinutes(1);
            store.RecordUpgradeSuccess(new PackageIdentity("winget", $"Pkg.{i:D3}"), "1.0.0", "2.0.0");
        }

        Assert.Equal(StuckUpgradeStore.MaximumEntries, store.Suppressed.Count);
        for (var i = 0; i < 15; i++)
            Assert.False(store.IsSuppressed(new PackageIdentity("winget", $"Pkg.{i:D3}"), "1.0.0", "2.0.0"));
        for (var i = 15; i < StuckUpgradeStore.MaximumEntries + 15; i++)
            Assert.True(store.IsSuppressed(new PackageIdentity("winget", $"Pkg.{i:D3}"), "1.0.0", "2.0.0"));
    }

    [Fact]
    public void ClearAndClearAllRemoveEntriesAndRaiseChanged()
    {
        var a = new PackageIdentity("winget", "Acme.A");
        var b = new PackageIdentity("winget", "Acme.B");
        var store = new StuckUpgradeStore(StorePath, threshold: 1);

        var events = 0;
        store.Changed += () => events++;

        store.RecordUpgradeSuccess(a, "1.0.0", "2.0.0");
        store.RecordUpgradeSuccess(b, "1.0.0", "2.0.0");
        Assert.Equal(2, events);

        store.Clear(a);
        Assert.Equal(3, events);
        Assert.False(store.IsSuppressed(a, "1.0.0", "2.0.0"));
        Assert.True(store.IsSuppressed(b, "1.0.0", "2.0.0"));

        // Limpar pacote inexistente não dispara Changed.
        store.Clear(a);
        Assert.Equal(3, events);

        store.ClearAll();
        Assert.Equal(4, events);
        Assert.Empty(store.Suppressed);

        // ClearAll com lista vazia não dispara Changed.
        store.ClearAll();
        Assert.Equal(4, events);
    }

    [Fact]
    public void RejectsInvalidConstructorArguments()
    {
        Assert.Throws<ArgumentException>(() => new StuckUpgradeStore("   "));
        Assert.Throws<ArgumentOutOfRangeException>(() => new StuckUpgradeStore(StorePath, threshold: 0));
    }

    [Fact]
    public async Task OrchestratorSuppressesRepeatedStuckUpgradesAndClearsOnUninstall()
    {
        var id = new PackageIdentity("fake", "Acme.Stuck");
        var provider = new FakeUpgradeProvider(id, "1.0.0", "2.0.0");
        var registry = new ProviderRegistry();
        registry.Register("fake", () => provider);

        var store = new StuckUpgradeStore(StorePath);
        using var orchestrator = new MultiProviderOrchestrator(registry)
        {
            StuckUpgrades = store,
        };

        var description = new OperationDescription("Acme Stuck", VersionBefore: "1.0.0", VersionAfter: "2.0.0");

        for (var i = 0; i < 2; i++)
        {
            var result = await orchestrator.UpgradeAsync(new InstallRequest(id), description: description);
            Assert.True(result.IsSuccess);
            Assert.Single((await orchestrator.GetUpgradesAsync()).Items);
        }

        var third = await orchestrator.UpgradeAsync(new InstallRequest(id), description: description);
        Assert.True(third.IsSuccess);

        // Após 3 tentativas sem avanço, o pacote é suprimido por padrão.
        Assert.Empty((await orchestrator.GetUpgradesAsync()).Items);

        // Com includeSuppressed: true, continua aparecendo.
        Assert.Single((await orchestrator.GetUpgradesAsync(includeSuppressed: true)).Items);

        // Desinstalar limpa o registro de loop.
        var uninstall = await orchestrator.UninstallAsync(new UninstallRequest(id));
        Assert.True(uninstall.IsSuccess);
        Assert.Empty(store.Suppressed);
        Assert.Single((await orchestrator.GetUpgradesAsync()).Items);
    }

    private sealed class FakeUpgradeProvider(PackageIdentity id, string installedVersion, string availableVersion) : IPackageProvider
    {
        public string ProviderId => id.ProviderId;

        public Task<OperationResult<bool>> CheckHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(true));

        public Task<OperationResult<IReadOnlyList<PackageSearchResult>>> SearchAsync(
            string query,
            int limit = 25,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok<IReadOnlyList<PackageSearchResult>>([]));

        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetInstalledAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok<IReadOnlyList<InstalledPackage>>([]));

        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetUpgradesAsync(
            bool includeUnknown = false,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok<IReadOnlyList<InstalledPackage>>(
                [new InstalledPackage(id, "Acme Stuck", installedVersion, availableVersion)]));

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
