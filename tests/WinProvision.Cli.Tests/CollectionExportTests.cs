using System.Text.Json;
using WinProvision.Cli.Output;
using WinProvision.Cli.Runtime;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Contracts.Provisioning;
using WinProvision.Core.Elevation;
using WinProvision.Core.Tools;
using WinProvision.Engine.Base.Bundles;
using WinProvision.Extensions.OfflinePackage;
using WinProvision.Orchestration;
using Xunit;

namespace WinProvision.Cli.Tests;

public sealed class CollectionExportTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("wp-collection-export-").FullName;

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public async Task ExportOnlineBuildsExpectedAppFolderStructure()
    {
        var msi = Path.Combine(_tempDir, "WinProvision.Store-2.0.0-x64.msi");
        var bundle = Path.Combine(_tempDir, "minha-colecao.ubundle");
        var office = Path.Combine(_tempDir, "meu-office.xml");
        var outRoot = Path.Combine(_tempDir, "midia");

        await File.WriteAllTextAsync(msi, "msi-stub");
        await File.WriteAllTextAsync(office, "<Configuration/>");
        using (var s = File.Create(bundle))
            PackageBundleCodec.Write(s, new PackageBundle([new BundleEntry("winget", "7zip.7zip", "7-Zip")]), BundleFormat.UniGetUI);

        var harness = Build();
        var code = await harness.Runner.RunAsync([
            "collection", "export", outRoot,
            "--collection", bundle,
            "--msi", msi,
            "--office", office,
            "--json",
        ]);

        Assert.Equal(ExitCodes.Success, code);
        var appDir = Path.Combine(outRoot, ProvisioningMediaLayout.AppRelativeFolder);
        Assert.True(File.Exists(Path.Combine(appDir, "WinProvision.Store-2.0.0-x64.msi")));
        Assert.True(File.Exists(Path.Combine(appDir, ProvisioningMediaLayout.OnlineCollectionFileName)));
        Assert.True(File.Exists(Path.Combine(appDir, ProvisioningMediaLayout.OfficeXmlFileName)));
    }

    [Fact]
    public void ResolveAppDirectoryDoesNotDuplicateSuffix()
    {
        var already = Path.Combine(_tempDir, ProvisioningMediaLayout.AppRelativeFolder);
        Assert.Equal(Path.GetFullPath(already), AppFolderExporter.ResolveAppDirectory(already));
        Assert.Equal(Path.GetFullPath(already), AppFolderExporter.ResolveAppDirectory(_tempDir));
    }

    [Fact]
    public async Task ExportWithMissingFilesReturnsUsageError()
    {
        var missing = Path.Combine(_tempDir, "missing.msi");
        var bundle = Path.Combine(_tempDir, "c.ubundle");
        await File.WriteAllTextAsync(bundle, "{}");

        var harness = Build();
        var code = await harness.Runner.RunAsync([
            "collection", "export", Path.Combine(_tempDir, "out"),
            "--collection", bundle,
            "--msi", missing,
            "--json",
        ]);

        Assert.Equal(ExitCodes.Usage, code);
    }

    [Fact]
    public void ReexportingRemovesOldExporterArtifactsAndPreservesUserFiles()
    {
        var outRoot = Path.Combine(_tempDir, "midia-limpa");
        var appDir = Path.Combine(outRoot, ProvisioningMediaLayout.AppRelativeFolder);
        Directory.CreateDirectory(appDir);

        var msiV1 = Path.Combine(_tempDir, "WinProvision.Store-2.0.0-x64.msi");
        var msiV2 = Path.Combine(_tempDir, "WinProvision.Store-2.1.0-x64.msi");
        var zip = Path.Combine(_tempDir, "offline.zip");
        var bundle = Path.Combine(_tempDir, "online.ubundle");
        var office = Path.Combine(_tempDir, "office.xml");
        var userFile = Path.Combine(appDir, "notas-do-usuario.txt");

        File.WriteAllText(msiV1, "v1");
        File.WriteAllText(msiV2, "v2");
        File.WriteAllText(zip, "zip");
        File.WriteAllText(bundle, "{}");
        File.WriteAllText(office, "<Configuration/>");
        File.WriteAllText(userFile, "nao apagar");

        // Primeira exportação: offline + office.xml + MSI v1.
        var first = AppFolderExporter.Export(new AppFolderExportRequest(
            outRoot, msiV1, OfflineZipPath: zip, OfficeXmlPath: office));
        Assert.True(first.IsSuccess);
        Assert.True(File.Exists(Path.Combine(appDir, ProvisioningMediaLayout.OfflineCollectionFileName)));
        Assert.True(File.Exists(Path.Combine(appDir, ProvisioningMediaLayout.OfficeXmlFileName)));
        Assert.True(File.Exists(Path.Combine(appDir, "WinProvision.Store-2.0.0-x64.msi")));

        // Segunda exportação: online + sem office.xml + MSI v2.
        var second = AppFolderExporter.Export(new AppFolderExportRequest(
            outRoot, msiV2, OnlineBundlePath: bundle));
        Assert.True(second.IsSuccess);

        Assert.False(File.Exists(Path.Combine(appDir, ProvisioningMediaLayout.OfflineCollectionFileName)));
        Assert.False(File.Exists(Path.Combine(appDir, ProvisioningMediaLayout.OfficeXmlFileName)));
        Assert.False(File.Exists(Path.Combine(appDir, "WinProvision.Store-2.0.0-x64.msi")));
        Assert.True(File.Exists(Path.Combine(appDir, ProvisioningMediaLayout.OnlineCollectionFileName)));
        Assert.True(File.Exists(Path.Combine(appDir, "WinProvision.Store-2.1.0-x64.msi")));
        Assert.True(File.Exists(userFile));
    }

    private Harness Build()
    {
        var registry = new ProviderRegistry();
        var services = new CliServices(
            registry,
            new MultiProviderOrchestrator(registry),
            new StubEngines(),
            Provisioning: null,
            new StubEnvironment(),
            _tempDir,
            new StubTools(),
            _tempDir,
            @"C:\Program Files\WinProvision Store\winprovision.exe");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        return new Harness(new CliRunner(services, stdout, stderr), stdout, stderr);
    }

    private sealed record Harness(CliRunner Runner, StringWriter Output, StringWriter Error);

    private sealed class StubEngines : ICliEngines
    {
        public Task<OperationResult<bool>> CheckHealthAsync(string providerId, CancellationToken cancellationToken) =>
            Task.FromResult(OperationResults.Ok(true));

        public Task<OperationResult> ProvisionAsync(string providerId, IProgress<OperationProgress>? progress, CancellationToken cancellationToken) =>
            Task.FromResult(OperationResult.Ok());
    }

    private sealed class StubEnvironment : IExecutionEnvironment
    {
        public WinProvision.Contracts.Execution.ExecutionContextInfo GetCurrent(
            WinProvision.Contracts.Execution.ExecutionPhase? explicitPhase = null) =>
            new(explicitPhase ?? WinProvision.Contracts.Execution.ExecutionPhase.Interactive,
                WinProvision.Contracts.Execution.PrivilegeLevel.StandardUser,
                IsInteractiveSession: false,
                "X64");
    }

    private sealed class StubTools : IToolLocator
    {
        public Task<OperationResult<ToolLocation>> ResolveAsync(string toolName, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Fail<ToolLocation>(OperationErrorCode.Unknown, "unused"));
    }
}
