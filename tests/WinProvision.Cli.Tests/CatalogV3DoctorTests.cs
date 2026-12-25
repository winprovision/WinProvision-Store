using System.Text.Json;
using WinProvision.Cli.Output;
using WinProvision.Cli.Runtime;
using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.Storage;
using WinProvision.Core.Tools;
using WinProvision.Orchestration;
using WinProvision.Providers.Provisioning.AppxCleanup;
using WinProvision.Providers.Provisioning.Office;
using WinProvision.Providers.Provisioning.Orchestrator;
using WinProvision.Providers.Provisioning.SystemTweaks;
using WinProvision.Providers.WinProvisionCatalog.Catalog;
using WinProvision.Providers.WinProvisionCatalog.Orchestrator;
using Xunit;

namespace WinProvision.Cli.Tests;

public sealed class CatalogV3DoctorTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"wp-catv3-doctor-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    [Fact]
    public async Task DoctorTextShowsCatalogStateSequenceAndAgeWhenCacheIsValid()
    {
        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        var status = new CatalogCacheStatus(
            HasCachedRoot: true,
            IsSignatureValid: true,
            AcceptedSequence: 128,
            CachedRootSequence: 128,
            GeneratedUtc: now.AddHours(-2).AddMinutes(-15),
            PackageCount: 1540,
            CacheTotalBytes: 65536,
            CacheEntryCount: 4);

        var harness = BuildDoctorHarness(() => status, new FixedTimeProvider(now));

        var code = await harness.Runner.RunAsync(["doctor"]);
        var output = harness.Output.ToString();

        Assert.Equal(ExitCodes.Failure, code); // Tools/ ausente no harness de teste, comportamento esperado.
        Assert.Contains("catalog-v3", output);
        Assert.Contains("pronto", output);
        Assert.Contains("válido", output);
        Assert.Contains("sequence 128", output);
        Assert.Contains("idade 2 h", output);
        Assert.Contains("1540 pacote(s)", output);
    }

    [Fact]
    public async Task DoctorJsonIncludesStructuredCatalogFieldsWhenCacheIsValid()
    {
        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        var generated = now.AddDays(-3);
        var status = new CatalogCacheStatus(
            HasCachedRoot: true,
            IsSignatureValid: true,
            AcceptedSequence: 256,
            CachedRootSequence: 256,
            GeneratedUtc: generated,
            PackageCount: 42,
            CacheTotalBytes: 12345,
            CacheEntryCount: 3);

        var harness = BuildDoctorHarness(() => status, new FixedTimeProvider(now));

        await harness.Runner.RunAsync(["doctor", "--json"]);
        var json = harness.Output.ToString().Trim();
        var envelope = JsonSerializer.Deserialize(json, CliJsonContext.Default.CliEnvelope);

        Assert.NotNull(envelope);
        var catalogItem = Assert.Single(envelope!.Items, item => item.Id == "catalog-v3");
        Assert.Equal("catalog", catalogItem.Kind);
        Assert.Equal("ready", catalogItem.Status);
        Assert.Contains("sequence 256", catalogItem.Detail);
        Assert.Contains("idade 3 d", catalogItem.Detail);

        Assert.NotNull(catalogItem.Catalog);
        Assert.Equal("ready", catalogItem.Catalog!.State);
        Assert.Equal(256, catalogItem.Catalog.Sequence);
        Assert.Equal(256, catalogItem.Catalog.AcceptedSequence);
        Assert.Equal(256, catalogItem.Catalog.CachedRootSequence);
        Assert.Equal(generated, catalogItem.Catalog.GeneratedUtc);
        Assert.Equal(3 * 86400L, catalogItem.Catalog.AgeSeconds);
        Assert.Equal("3 d", catalogItem.Catalog.Age);
        Assert.Equal(42, catalogItem.Catalog.PackageCount);
        Assert.Equal(12345, catalogItem.Catalog.CacheBytes);
        Assert.Equal(3, catalogItem.Catalog.CacheEntries);
    }

    [Fact]
    public async Task DoctorTextAndJsonReportEmptyCacheCleanly()
    {
        var emptyStatus = new CatalogCacheStatus(
            HasCachedRoot: false,
            IsSignatureValid: false,
            AcceptedSequence: null,
            CachedRootSequence: null,
            GeneratedUtc: null,
            PackageCount: null,
            CacheTotalBytes: 0,
            CacheEntryCount: 0);

        var textHarness = BuildDoctorHarness(() => emptyStatus, new FixedTimeProvider(DateTimeOffset.UtcNow));
        await textHarness.Runner.RunAsync(["doctor"]);
        var text = textHarness.Output.ToString();

        Assert.Contains("catalog-v3", text);
        Assert.Contains("vazio", text);
        Assert.Contains("sem cache", text);
        Assert.Contains("sequence n/d", text);
        Assert.Contains("idade n/d", text);

        var jsonHarness = BuildDoctorHarness(() => emptyStatus, new FixedTimeProvider(DateTimeOffset.UtcNow));
        await jsonHarness.Runner.RunAsync(["doctor", "--json"]);
        var envelope = JsonSerializer.Deserialize(jsonHarness.Output.ToString().Trim(), CliJsonContext.Default.CliEnvelope);

        Assert.NotNull(envelope);
        var catalogItem = Assert.Single(envelope!.Items, item => item.Id == "catalog-v3");
        Assert.Equal("empty", catalogItem.Status);
        Assert.NotNull(catalogItem.Catalog);
        Assert.Equal("empty", catalogItem.Catalog!.State);
        Assert.Null(catalogItem.Catalog.Sequence);
        Assert.Null(catalogItem.Catalog.AgeSeconds);
        Assert.Equal("n/d", catalogItem.Catalog.Age);
        Assert.Equal(0, catalogItem.Catalog.CacheBytes);
        Assert.Equal(0, catalogItem.Catalog.CacheEntries);
    }

    [Fact]
    public async Task DoctorTextAndJsonReportInvalidSignatureOrMissingKey()
    {
        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        var invalidSigStatus = new CatalogCacheStatus(
            HasCachedRoot: true,
            IsSignatureValid: false,
            AcceptedSequence: 99,
            CachedRootSequence: 99,
            GeneratedUtc: now.AddMinutes(-30),
            PackageCount: 10,
            CacheTotalBytes: 4096,
            CacheEntryCount: 2);

        var textHarness = BuildDoctorHarness(() => invalidSigStatus, new FixedTimeProvider(now));
        await textHarness.Runner.RunAsync(["doctor"]);
        var text = textHarness.Output.ToString();

        Assert.Contains("catalog-v3", text);
        Assert.Contains("assinatura inválida", text);
        Assert.Contains("assinatura inválida ou chave ausente", text);
        Assert.Contains("sequence 99", text);
        Assert.Contains("idade 30 min", text);

        var jsonHarness = BuildDoctorHarness(() => invalidSigStatus, new FixedTimeProvider(now));
        await jsonHarness.Runner.RunAsync(["doctor", "--json"]);
        var envelope = JsonSerializer.Deserialize(jsonHarness.Output.ToString().Trim(), CliJsonContext.Default.CliEnvelope);

        Assert.NotNull(envelope);
        var catalogItem = Assert.Single(envelope!.Items, item => item.Id == "catalog-v3");
        Assert.Equal("signature-invalid", catalogItem.Status);
        Assert.NotNull(catalogItem.Catalog);
        Assert.Equal("signature-invalid", catalogItem.Catalog!.State);
        Assert.Equal(99, catalogItem.Catalog.Sequence);
        Assert.Equal(1800L, catalogItem.Catalog.AgeSeconds);
        Assert.Equal("30 min", catalogItem.Catalog.Age);
    }

    [Fact]
    public async Task DoctorReportsCorruptCacheWhenCachedRootMetadataCannotBeRead()
    {
        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        var corruptStatus = new CatalogCacheStatus(
            HasCachedRoot: true,
            IsSignatureValid: false,
            AcceptedSequence: 55,
            CachedRootSequence: null,
            GeneratedUtc: null,
            PackageCount: null,
            CacheTotalBytes: 512,
            CacheEntryCount: 2);

        var jsonHarness = BuildDoctorHarness(() => corruptStatus, new FixedTimeProvider(now));
        await jsonHarness.Runner.RunAsync(["doctor", "--json"]);
        var envelope = JsonSerializer.Deserialize(jsonHarness.Output.ToString().Trim(), CliJsonContext.Default.CliEnvelope);

        Assert.NotNull(envelope);
        var catalogItem = Assert.Single(envelope!.Items, item => item.Id == "catalog-v3");
        Assert.Equal("corrupt", catalogItem.Status);
        Assert.Contains("cache corrompido", catalogItem.Detail);
        Assert.NotNull(catalogItem.Catalog);
        Assert.Equal("corrupt", catalogItem.Catalog!.State);
        Assert.Equal(55, catalogItem.Catalog.Sequence);
        Assert.Equal("n/d", catalogItem.Catalog.Age);
    }

    [Fact]
    public async Task ApplySetupCompleteLogsCatalogV3RouteAndReasonToPhaseLogAndStderr()
    {
        Directory.CreateDirectory(_tempRoot);
        var logDir = Path.Combine(_tempRoot, "Logs");
        var profilePath = Path.Combine(_tempRoot, "setup.json");
        await File.WriteAllTextAsync(profilePath,
            """{"schemaVersion":1,"packages":[{"provider":"winget","id":"Example.App","scope":"Machine"}]}""");

        var catalogApplier = new StubCatalogPackageApplier(_ =>
            CatalogApplyResult.Installed("instalado via cache verificado"));
        var harness = BuildApplyHarness(logDir, catalogApplier, ExecutionPhase.SetupComplete);

        var code = await harness.Runner.RunAsync(["apply", profilePath, "--phase", "setup-complete"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("Instalando", harness.Error.ToString());
        Assert.Contains("Verificando", harness.Error.ToString());
        Assert.DoesNotContain("[catalog.route]", harness.Error.ToString());

        var logFile = Path.Combine(logDir, "setup-complete.log");
        Assert.True(File.Exists(logFile));
        var logText = await File.ReadAllTextAsync(logFile);
        Assert.Contains("[catalog.route]", logText);
        Assert.Contains("[catalog-v3]", logText);
        Assert.Contains("Example.App", logText);
        Assert.Contains("instalado via cache verificado", logText);
    }

    [Fact]
    public async Task ApplyFirstLogonWithJsonLogsWinGetFallbackRouteAndReasonToPhaseLog()
    {
        Directory.CreateDirectory(_tempRoot);
        var logDir = Path.Combine(_tempRoot, "Logs");
        var profilePath = Path.Combine(_tempRoot, "first-logon.json");
        await File.WriteAllTextAsync(profilePath,
            """{"schemaVersion":1,"packages":[{"provider":"winget","id":"Fallback.App","scope":"User"}]}""");

        var catalogApplier = new StubCatalogPackageApplier(_ =>
            CatalogApplyResult.Fallback("pacote ausente no catálogo v3"));
        var harness = BuildApplyHarness(logDir, catalogApplier, ExecutionPhase.FirstLogon);

        var code = await harness.Runner.RunAsync(["apply", profilePath, "--phase", "first-logon", "--json"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Equal(1, harness.WinGetProvider.Installs);

        var logFile = Path.Combine(logDir, "first-logon.log");
        Assert.True(File.Exists(logFile));
        var logText = await File.ReadAllTextAsync(logFile);
        Assert.Contains("[catalog.route]", logText);
        Assert.Contains("[winget]", logText);
        Assert.Contains("Fallback.App", logText);
        Assert.Contains("pacote ausente no catálogo v3", logText);
    }

    private Harness BuildDoctorHarness(Func<CatalogCacheStatus> catalogStatus, TimeProvider clock)
    {
        var registry = new ProviderRegistry();
        var provider = new FakeWinGetProvider();
        registry.Register(provider.ProviderId, () => provider);

        var toolsRoot = Path.Combine(_tempRoot, "tools-missing");
        var services = new CliServices(
            registry,
            new MultiProviderOrchestrator(registry),
            new FakeEngines(),
            Provisioning: null,
            Environment: new ExecutionEnvironment(),
            ToolsRoot: toolsRoot,
            Tools: new ToolRegistry(toolsRoot, "win-x64"),
            LogDirectory: null,
            ExecutablePath: "winprovision.exe",
            CatalogStatus: catalogStatus,
            Clock: clock);

        var output = new StringWriter();
        var error = new StringWriter();
        return new Harness(new CliRunner(services, output, error), output, error, provider);
    }

    private Harness BuildApplyHarness(string logDir, ICatalogPackageApplier catalogApplier, ExecutionPhase phase)
    {
        var registry = new ProviderRegistry();
        var provider = new FakeWinGetProvider();
        registry.Register(provider.ProviderId, () => provider);

        var multi = new MultiProviderOrchestrator(registry);
        var packageApplier = new ProfilePackageApplier(
            multi,
            bootstrappers: null,
            checkNetwork: null,
            retryDelay: TimeSpan.Zero,
            networkAttempts: 1,
            catalogApplier: catalogApplier,
            executionPhase: phase);

        var regService = new WindowsRegistryService();
        var processes = new ProcessRunner();
        var provisioning = new ProvisioningOrchestrator(
            new SystemTweakEngine(regService),
            new AppxCleanupService(processes),
            new OfficeInstaller(new NoDownloads(), processes, _tempRoot),
            regService,
            packages: packageApplier);

        var toolsRoot = Path.Combine(_tempRoot, "tools-missing");
        var services = new CliServices(
            registry,
            multi,
            new FakeEngines(),
            Provisioning: provisioning,
            Environment: new ExecutionEnvironment(),
            ToolsRoot: toolsRoot,
            Tools: new ToolRegistry(toolsRoot, "win-x64"),
            LogDirectory: logDir,
            ExecutablePath: "winprovision.exe");

        var output = new StringWriter();
        var error = new StringWriter();
        return new Harness(new CliRunner(services, output, error), output, error, provider);
    }

    private sealed record Harness(CliRunner Runner, StringWriter Output, StringWriter Error, FakeWinGetProvider WinGetProvider);

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class StubCatalogPackageApplier(Func<CatalogApplyRequest, CatalogApplyResult> handler) : ICatalogPackageApplier
    {
        public Task<CatalogApplyResult> TryInstallAsync(
            CatalogApplyRequest request,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(request));

        public CatalogCacheStatus GetCacheStatus() =>
            new(false, false, null, null, null, null, 0, 0);
    }

    private sealed class NoDownloads : WinProvision.Contracts.Download.IDownloadService
    {
        public Task<OperationResult> DownloadAsync(WinProvision.Contracts.Download.DownloadRequest request,
            IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeEngines : ICliEngines
    {
        public Task<OperationResult<bool>> CheckHealthAsync(string providerId, CancellationToken cancellationToken) =>
            Task.FromResult(OperationResults.Ok(true));

        public Task<OperationResult> ProvisionAsync(string providerId, IProgress<OperationProgress>? progress, CancellationToken cancellationToken) =>
            Task.FromResult(OperationResult.Ok());
    }

    private sealed class FakeWinGetProvider : IPackageProvider
    {
        public string ProviderId => ProviderIds.WinGet;

        public int Installs { get; private set; }

        public Task<OperationResult<bool>> CheckHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(true));

        public Task<OperationResult<IReadOnlyList<PackageSearchResult>>> SearchAsync(string query, int limit = 25, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok<IReadOnlyList<PackageSearchResult>>([]));

        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetInstalledAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok<IReadOnlyList<InstalledPackage>>([]));

        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetUpgradesAsync(bool includeUnknown = false, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok<IReadOnlyList<InstalledPackage>>([]));

        public Task<OperationResult> InstallAsync(InstallRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Installs++;
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> UpgradeAsync(InstallRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult.Ok());

        public Task<OperationResult> UninstallAsync(UninstallRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult.Ok());
    }
}
