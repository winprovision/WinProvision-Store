using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using WinProvision.Contracts.Download;
using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Orchestration;
using WinProvision.Providers.WinProvisionCatalog.Catalog;
using WinProvision.Providers.WinProvisionCatalog.Installer;
using WinProvision.Providers.WinProvisionCatalog.Orchestrator;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class CatalogV3OrchestratorTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "wp-catalog-orch-" + Guid.NewGuid().ToString("N"));

    public CatalogV3OrchestratorTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // -------------------------------------------------------------------------
    // Condições de reserva (FallbackAllowed -> WinGet chamado)
    // -------------------------------------------------------------------------

    [Fact]
    public async Task FallbackWhenPackageNotFoundCallsWinGet()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalog = BuildCatalog(ecdsa, [Pkg("Other.App", "1.0.0", [Inst()])]);
        var harness = CreateHarness(ecdsa.ExportSubjectPublicKeyInfoPem(), CreateServingHandler(catalog));

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Missing.App", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.WinGet.Installs);
        Assert.Contains(harness.Routes, r => r.Contains("winget", StringComparison.OrdinalIgnoreCase) && r.Contains("reserva", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task FallbackWhenNotInstallableCallsWinGet()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalog = BuildCatalog(ecdsa, [Pkg("Example.App", "1.0.0", [Inst(installable: false, uninstallableReason: "Sem switch silencioso confiável.")])]);
        var harness = CreateHarness(ecdsa.ExportSubjectPublicKeyInfoPem(), CreateServingHandler(catalog));

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.WinGet.Installs);
        Assert.Empty(harness.ProcessRunner.Calls);
    }

    [Fact]
    public async Task FallbackWhenCatalogOfflineCallsWinGet()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var handler = new StubCatalogHandler(_ => throw new HttpRequestException("Sem conectividade."));
        var harness = CreateHarness(ecdsa.ExportSubjectPublicKeyInfoPem(), handler);

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.WinGet.Installs);
    }

    [Fact]
    public async Task FallbackWhenCatalogNetworkErrorCallsWinGet()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var handler = new StubCatalogHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var harness = CreateHarness(ecdsa.ExportSubjectPublicKeyInfoPem(), handler);

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.WinGet.Installs);
    }

    [Fact]
    public async Task FallbackWhenSignatureInvalidCallsWinGet()
    {
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalog = BuildCatalog(signer, [Pkg("Example.App", "1.0.0", [Inst()])]);
        var harness = CreateHarness(otherKey.ExportSubjectPublicKeyInfoPem(), CreateServingHandler(catalog));

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.WinGet.Installs);
    }

    [Fact]
    public async Task FallbackWhenPublicKeyMissingCallsWinGet()
    {
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalog = BuildCatalog(signer, [Pkg("Example.App", "1.0.0", [Inst()])]);
        var harness = CreateHarness(publicKeyPem: null, CreateServingHandler(catalog));

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.WinGet.Installs);
    }

    [Fact]
    public async Task FallbackWhenHashMismatchCallsWinGet()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalog = BuildCatalog(ecdsa, [Pkg("Example.App", "1.0.0", [Inst()])]);
        var handler = new StubCatalogHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/root.json", StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.RootBytes);
            if (path.EndsWith("/root.json.sig", StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.RootSigBytes);
            if (path.EndsWith("/" + catalog.SearchPath, StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.SearchBrotliBytes);
            if (catalog.Files.TryGetValue(path.TrimStart('/'), out var fileBytes))
            {
                if (path.Contains("/app.", StringComparison.Ordinal) && !path.Contains("/@versions/", StringComparison.Ordinal))
                    return StubCatalogHandler.OkBytes(Encoding.UTF8.GetBytes("{}"));
                return StubCatalogHandler.OkBytes(fileBytes);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var harness = CreateHarness(ecdsa.ExportSubjectPublicKeyInfoPem(), handler);

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.WinGet.Installs);
    }

    [Fact]
    public async Task FallbackWhenSizeMismatchCallsWinGet()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalog = BuildCatalog(ecdsa, [Pkg("Example.App", "1.0.0", [Inst()])]);
        var handler = new StubCatalogHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/root.json", StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.RootBytes);
            if (path.EndsWith("/root.json.sig", StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.RootSigBytes);
            if (path.EndsWith("/" + catalog.SearchPath, StringComparison.Ordinal))
            {
                // Retorna bytes extras que não correspondem ao tamanho declarado no root.json
                var modified = new byte[catalog.SearchBrotliBytes.Length + 1];
                catalog.SearchBrotliBytes.CopyTo(modified, 0);
                return StubCatalogHandler.OkBytes(modified);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var harness = CreateHarness(ecdsa.ExportSubjectPublicKeyInfoPem(), handler);

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.WinGet.Installs);
    }

    [Fact]
    public async Task FallbackWhenSchemaUnsupportedCallsWinGet()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalog = BuildCatalog(ecdsa, [Pkg("Example.App", "1.0.0", [Inst()])], rootSchema: 99);
        var harness = CreateHarness(ecdsa.ExportSubjectPublicKeyInfoPem(), CreateServingHandler(catalog));

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.WinGet.Installs);
    }

    [Fact]
    public async Task FallbackWhenSequenceRollbackCallsWinGet()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = ecdsa.ExportSubjectPublicKeyInfoPem();
        var newer = BuildCatalog(ecdsa, [Pkg("Example.App", "1.0.0", [Inst()])], sequence: 50);
        var older = BuildCatalog(ecdsa, [Pkg("Example.App", "1.0.0", [Inst()])], sequence: 49);

        var handler = CreateServingHandler(newer);
        var harness = CreateHarness(publicPem, handler);

        var first = await harness.Client.GetRootAsync();
        Assert.True(first.IsSuccess);

        handler.SetResponder(CreateServingHandler(older).Responder);

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.WinGet.Installs);
    }

    [Fact]
    public async Task FallbackWhenUnsafePathCallsWinGet()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalog = BuildCatalog(
            ecdsa,
            [Pkg("Example.App", "1.0.0", [Inst()])],
            searchPathOverride: "../outside/search.json.br");
        var harness = CreateHarness(ecdsa.ExportSubjectPublicKeyInfoPem(), CreateServingHandler(catalog));

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.WinGet.Installs);
    }

    [Fact]
    public async Task FallbackWhenInvalidJsonCallsWinGet()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var badRoot = Encoding.UTF8.GetBytes("{not-valid-json");
        var sig = SignBytes(ecdsa, badRoot);
        var handler = new StubCatalogHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/root.json", StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(badRoot);
            if (path.EndsWith("/root.json.sig", StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(sig);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var harness = CreateHarness(ecdsa.ExportSubjectPublicKeyInfoPem(), handler);

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.WinGet.Installs);
    }

    [Fact]
    public async Task FallbackWhenResponseTooLargeCallsWinGet()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalog = BuildCatalog(ecdsa, [Pkg("Example.App", "1.0.0", [Inst()])]);
        var harness = CreateHarness(
            ecdsa.ExportSubjectPublicKeyInfoPem(),
            CreateServingHandler(catalog),
            maxRootBytes: 16);

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.WinGet.Installs);
    }

    [Fact]
    public async Task FallbackWhenRequestedVersionMissingCallsWinGet()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalog = BuildCatalog(ecdsa, [Pkg("Example.App", "1.0.0", [Inst()])]);
        var harness = CreateHarness(ecdsa.ExportSubjectPublicKeyInfoPem(), CreateServingHandler(catalog));

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", Version: "9.9.9", PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.WinGet.Installs);
    }

    [Fact]
    public async Task FallbackWhenArchitectureIncompatibleCallsWinGet()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalog = BuildCatalog(ecdsa, [Pkg("Example.App", "1.0.0", [Inst(architecture: "arm64")])]);
        var harness = CreateHarness(
            ecdsa.ExportSubjectPublicKeyInfoPem(),
            CreateServingHandler(catalog),
            architecture: "x64");

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.WinGet.Installs);
    }

    [Fact]
    public async Task FallbackWhenScopeIncompatibleCallsWinGet()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalog = BuildCatalog(ecdsa, [Pkg("Example.App", "1.0.0", [Inst(scope: "user")])]);
        var harness = CreateHarness(ecdsa.ExportSubjectPublicKeyInfoPem(), CreateServingHandler(catalog));

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Machine),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.WinGet.Installs);
    }

    [Theory]
    [InlineData("portable", null)]
    [InlineData("msix", null)]
    [InlineData("zip", null)]
    public async Task FallbackWhenInstallerTypeDelegatedToWinGetCallsWinGet(string type, string? nestedType)
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalog = BuildCatalog(ecdsa, [Pkg("Example.App", "1.0.0", [Inst(type: type, nestedType: nestedType)])]);
        var downloadCalled = false;
        var harness = CreateHarness(
            ecdsa.ExportSubjectPublicKeyInfoPem(),
            CreateServingHandler(catalog),
            downloadHandler: _ =>
            {
                downloadCalled = true;
                return OperationResult.Ok();
            });

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.WinGet.Installs);
        Assert.False(downloadCalled);
        Assert.Empty(harness.ProcessRunner.Calls);
    }

    [Fact]
    public async Task FallbackWhenDownloadFailsBeforeInstallerStartsCallsWinGet()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payload = "binary"u8.ToArray();
        var catalog = BuildCatalog(ecdsa, [Pkg("Example.App", "1.0.0", [Inst(sha256: Sha256Hex(payload))])]);
        var harness = CreateHarness(
            ecdsa.ExportSubjectPublicKeyInfoPem(),
            CreateServingHandler(catalog),
            downloadHandler: _ => OperationResult.Fail(OperationErrorCode.NetworkUnavailable, "Falha ao baixar instalador."));

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.WinGet.Installs);
        Assert.Empty(harness.ProcessRunner.Calls);
    }

    [Fact]
    public async Task FallbackWhenDependencyCycleDetectedCallsWinGet()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payload = "binary"u8.ToArray();
        var sha = Sha256Hex(payload);
        var catalog = BuildCatalog(
            ecdsa,
            [
                Pkg("App.A", "1.0.0", [Inst(sha256: sha, dependencies: [new CatalogDependency { Id = "App.B" }])]),
                Pkg("App.B", "1.0.0", [Inst(sha256: sha, dependencies: [new CatalogDependency { Id = "App.A" }])])
            ]);
        var downloadCalled = false;
        var harness = CreateHarness(
            ecdsa.ExportSubjectPublicKeyInfoPem(),
            CreateServingHandler(catalog),
            downloadHandler: _ =>
            {
                downloadCalled = true;
                return OperationResult.Ok();
            });

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "App.A", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.WinGet.Installs);
        Assert.False(downloadCalled);
        Assert.Empty(harness.ProcessRunner.Calls);
    }

    // -------------------------------------------------------------------------
    // Casos SEM reserva (FailedNoFallback / Cancelled -> WinGet NÃO chamado)
    // -------------------------------------------------------------------------

    [Fact]
    public async Task NoFallbackWhenStartedInstallerFailsWithCommonExitCode()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payload = "installer"u8.ToArray();
        var catalog = BuildCatalog(ecdsa, [Pkg("Example.App", "1.0.0", [Inst(sha256: Sha256Hex(payload))])]);
        var harness = CreateHarness(
            ecdsa.ExportSubjectPublicKeyInfoPem(),
            CreateServingHandler(catalog),
            downloadHandler: WritePayload(payload),
            processHandler: _ => new ProcessRunResult(1603, "", "fatal error", false));

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.ProcessNonZeroExit, result.ErrorCode);
        Assert.Equal(1603, result.NativeExitCode);
        Assert.Equal(0, harness.WinGet.Installs);
        Assert.Single(harness.ProcessRunner.Calls);
        Assert.Contains(harness.Routes, r => r.Contains("sem reserva", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task NoFallbackWhenStartedInstallerReturnsAlreadyInstalled1638()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payload = "installer"u8.ToArray();
        var catalog = BuildCatalog(ecdsa, [Pkg("Example.App", "1.0.0", [Inst(type: "msi", sha256: Sha256Hex(payload))])]);
        var harness = CreateHarness(
            ecdsa.ExportSubjectPublicKeyInfoPem(),
            CreateServingHandler(catalog),
            downloadHandler: WritePayload(payload),
            processHandler: _ => new ProcessRunResult(1638, "", "", false));

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.False(result.IsSuccess);
        Assert.Equal(1638, result.NativeExitCode);
        Assert.Contains("1638", result.Message);
        Assert.Equal(0, harness.WinGet.Installs);
        Assert.Contains(harness.Routes, r => r.Contains("sem reserva", StringComparison.OrdinalIgnoreCase) && r.Contains("1638", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NoFallbackWhenCancelledBeforeExecution()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalog = BuildCatalog(ecdsa, [Pkg("Example.App", "1.0.0", [Inst()])]);
        var harness = CreateHarness(ecdsa.ExportSubjectPublicKeyInfoPem(), CreateServingHandler(catalog));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress,
            cts.Token);

        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.Equal(0, harness.WinGet.Installs);
        Assert.Empty(harness.ProcessRunner.Calls);
    }

    [Fact]
    public async Task NoFallbackWhenCancelledDuringExecution()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payload = "installer"u8.ToArray();
        var catalog = BuildCatalog(ecdsa, [Pkg("Example.App", "1.0.0", [Inst(sha256: Sha256Hex(payload))])]);
        using var cts = new CancellationTokenSource();
        var harness = CreateHarness(
            ecdsa.ExportSubjectPublicKeyInfoPem(),
            CreateServingHandler(catalog),
            downloadHandler: WritePayload(payload),
            processHandler: _ =>
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            });

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress,
            cts.Token);

        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.Equal(0, harness.WinGet.Installs);
        Assert.Single(harness.ProcessRunner.Calls);
    }

    [Fact]
    public async Task NoFallbackWhenUacRefused()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payload = "installer"u8.ToArray();
        var catalog = BuildCatalog(ecdsa, [Pkg("Example.App", "1.0.0", [Inst(elevation: "required", sha256: Sha256Hex(payload))])]);
        var harness = CreateHarness(
            ecdsa.ExportSubjectPublicKeyInfoPem(),
            CreateServingHandler(catalog),
            downloadHandler: WritePayload(payload),
            elevationHandler: (_, _) => OperationResults.Fail<ElevatedCommand>(OperationErrorCode.Cancelled, "UAC recusado pelo usuário."));

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.Equal(0, harness.WinGet.Installs);
        Assert.Empty(harness.ProcessRunner.Calls);
    }

    [Fact]
    public async Task NoFallbackWhenFirstLogonRequiresElevation()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payload = "installer"u8.ToArray();
        var catalog = BuildCatalog(ecdsa, [Pkg("Example.App", "1.0.0", [Inst(elevation: "required", sha256: Sha256Hex(payload))])]);
        var harness = CreateHarness(
            ecdsa.ExportSubjectPublicKeyInfoPem(),
            CreateServingHandler(catalog),
            phase: ExecutionPhase.FirstLogon,
            downloadHandler: WritePayload(payload));

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.ElevationRequired, result.ErrorCode);
        Assert.Equal(0, harness.WinGet.Installs);
        Assert.Empty(harness.ProcessRunner.Calls);
    }

    [Fact]
    public async Task NoFallbackWhenArpVerificationFailsAfterZeroExit()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payload = "installer"u8.ToArray();
        var catalog = BuildCatalog(
            ecdsa,
            [Pkg("Example.App", "1.0.0", [Inst(sha256: Sha256Hex(payload), productCode: "{11111111-1111-1111-1111-111111111111}")])]);
        var harness = CreateHarness(
            ecdsa.ExportSubjectPublicKeyInfoPem(),
            CreateServingHandler(catalog),
            downloadHandler: WritePayload(payload),
            processHandler: _ => new ProcessRunResult(0, "", "", false),
            productVerifier: new FakeProductVerifier((_, _, _, _) => false));

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.RegistryError, result.ErrorCode);
        Assert.Equal(0, harness.WinGet.Installs);
        Assert.Single(harness.ProcessRunner.Calls);
    }

    // -------------------------------------------------------------------------
    // Fases, provedores e registro de motor/motivo
    // -------------------------------------------------------------------------

    [Fact]
    public async Task InteractivePhaseSkipsCatalogAndUsesWinGetDirectly()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalogRequests = 0;
        var handler = new StubCatalogHandler(_ =>
        {
            catalogRequests++;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var harness = CreateHarness(
            ecdsa.ExportSubjectPublicKeyInfoPem(),
            handler,
            phase: ExecutionPhase.Interactive);

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, catalogRequests);
        Assert.Equal(1, harness.WinGet.Installs);
        Assert.Contains(harness.Routes, r => r.Contains("winget", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SetupCompletePhaseTriesCatalogFirstAndSkipsWinGetOnSuccess()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payload = "inno-binary"u8.ToArray();
        var catalog = BuildCatalog(ecdsa, [Pkg("Example.App", "1.0.0", [Inst(sha256: Sha256Hex(payload))])]);
        var winGetBootstraps = 0;
        var harness = CreateHarness(
            ecdsa.ExportSubjectPublicKeyInfoPem(),
            CreateServingHandler(catalog),
            phase: ExecutionPhase.SetupComplete,
            downloadHandler: WritePayload(payload),
            winGetBootstrap: (_, _) =>
            {
                winGetBootstraps++;
                return Task.FromResult(OperationResult.Ok());
            });

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, winGetBootstraps);
        Assert.Equal(0, harness.WinGet.Installs);
        Assert.Single(harness.ProcessRunner.Calls);
        Assert.Contains(harness.Routes, r => r.Contains("catalog-v3", StringComparison.Ordinal) && r.Contains("instalado pelo catálogo v3", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FirstLogonPhaseTriesCatalogFirstAndSkipsWinGetOnRebootRequired()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payload = "inno-binary"u8.ToArray();
        var catalog = BuildCatalog(
            ecdsa,
            [Pkg("Example.App", "1.0.0", [Inst(elevation: "prohibited", sha256: Sha256Hex(payload), rebootCodes: [3010])])]);
        var harness = CreateHarness(
            ecdsa.ExportSubjectPublicKeyInfoPem(),
            CreateServingHandler(catalog),
            phase: ExecutionPhase.FirstLogon,
            downloadHandler: WritePayload(payload),
            processHandler: _ => new ProcessRunResult(3010, "", "", false));

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(OperationStatus.NeedsReboot, result.Status);
        Assert.Equal(0, harness.WinGet.Installs);
        Assert.Single(harness.ProcessRunner.Calls);
        Assert.Contains(harness.Routes, r => r.Contains("catalog-v3", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("choco")]
    [InlineData("msstore")]
    public async Task NonWinGetProvidersInSetupCompleteSkipCatalog(string provider)
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalogRequests = 0;
        var handler = new StubCatalogHandler(_ =>
        {
            catalogRequests++;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var harness = CreateHarness(
            ecdsa.ExportSubjectPublicKeyInfoPem(),
            handler,
            phase: ExecutionPhase.SetupComplete);

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem(provider, "Some.Package", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, catalogRequests);
        Assert.Equal(0, harness.WinGet.Installs);
        Assert.Equal(provider == "choco" ? 1 : 0, harness.Choco.Installs);
        Assert.Equal(provider == "msstore" ? 1 : 0, harness.Store.Installs);
    }

    // -------------------------------------------------------------------------
    // Dependências e diagnóstico de cache
    // -------------------------------------------------------------------------

    [Fact]
    public async Task DependenciesAreInstalledInOrderBeforeRootPackageViaCatalog()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var depPayload = "dep-binary"u8.ToArray();
        var rootPayload = "root-binary"u8.ToArray();
        var catalog = BuildCatalog(
            ecdsa,
            [
                Pkg("Root.App", "2.0.0", [Inst(sha256: Sha256Hex(rootPayload), silentArgs: "/ROOT", dependencies: [new CatalogDependency { Id = "Base.Runtime" }])]),
                Pkg("Base.Runtime", "1.0.0", [Inst(sha256: Sha256Hex(depPayload), silentArgs: "/DEP")])
            ]);

        var executedOrder = new List<IReadOnlyList<string>>();
        var harness = CreateHarness(
            ecdsa.ExportSubjectPublicKeyInfoPem(),
            CreateServingHandler(catalog),
            downloadHandler: req =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(req.DestinationPath)!);
                var data = req.ExpectedSha256 == Sha256Hex(depPayload) ? depPayload : rootPayload;
                File.WriteAllBytes(req.DestinationPath, data);
                return OperationResult.Ok(req.DestinationPath);
            },
            processHandler: opts =>
            {
                executedOrder.Add(opts.Arguments);
                return new ProcessRunResult(0, "", "", false);
            });

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Root.App", null, PackageScope.Default, CustomArguments: "--root-only"),
            harness.Progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, harness.WinGet.Installs);
        Assert.Equal(2, executedOrder.Count);
        Assert.Equal(["/DEP"], executedOrder[0]);
        Assert.Equal(["/ROOT", "--root-only"], executedOrder[1]);
    }

    [Fact]
    public async Task DependencyFailureAfterStartStopsWithoutFallback()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var depPayload = "dep-binary"u8.ToArray();
        var rootPayload = "root-binary"u8.ToArray();
        var catalog = BuildCatalog(
            ecdsa,
            [
                Pkg("Root.App", "2.0.0", [Inst(sha256: Sha256Hex(rootPayload), silentArgs: "/ROOT", dependencies: [new CatalogDependency { Id = "Base.Runtime" }])]),
                Pkg("Base.Runtime", "1.0.0", [Inst(sha256: Sha256Hex(depPayload), silentArgs: "/DEP")])
            ]);

        var harness = CreateHarness(
            ecdsa.ExportSubjectPublicKeyInfoPem(),
            CreateServingHandler(catalog),
            downloadHandler: WritePayload(depPayload),
            processHandler: _ => new ProcessRunResult(1603, "", "dep failed", false));

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Root.App", null, PackageScope.Default),
            harness.Progress);

        Assert.False(result.IsSuccess);
        Assert.Equal(1603, result.NativeExitCode);
        Assert.Equal(0, harness.WinGet.Installs);
        Assert.Single(harness.ProcessRunner.Calls);
    }

    [Fact]
    public async Task GetCacheStatusDelegatesToCatalogClient()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payload = "binary"u8.ToArray();
        var catalog = BuildCatalog(ecdsa, [Pkg("Example.App", "1.0.0", [Inst(sha256: Sha256Hex(payload))])], sequence: 42);
        var harness = CreateHarness(
            ecdsa.ExportSubjectPublicKeyInfoPem(),
            CreateServingHandler(catalog),
            downloadHandler: WritePayload(payload));

        var result = await harness.Applier.InstallAsync(
            new PackageApplyItem("winget", "Example.App", null, PackageScope.Default),
            harness.Progress);

        Assert.True(result.IsSuccess);
        var status = harness.Orchestrator.GetCacheStatus();
        Assert.True(status.HasCachedRoot);
        Assert.True(status.IsSignatureValid);
        Assert.Equal(42, status.AcceptedSequence);
        Assert.Equal(42, status.CachedRootSequence);
    }

    // -------------------------------------------------------------------------
    // Infraestrutura de teste
    // -------------------------------------------------------------------------

    private TestHarness CreateHarness(
        string? publicKeyPem,
        StubCatalogHandler handler,
        ExecutionPhase phase = ExecutionPhase.SetupComplete,
        string architecture = "x64",
        long maxRootBytes = CatalogClientOptions.DefaultMaxRootBytes,
        Func<DownloadRequest, OperationResult>? downloadHandler = null,
        Func<ProcessRunOptions, ProcessRunResult>? processHandler = null,
        Func<string, IReadOnlyList<string>, OperationResult<ElevatedCommand>>? elevationHandler = null,
        IInstalledProductVerifier? productVerifier = null,
        Func<IProgress<OperationProgress>?, CancellationToken, Task<OperationResult>>? winGetBootstrap = null)
    {
        var cacheDir = Path.Combine(_tempRoot, "cache-" + Guid.NewGuid().ToString("N"));
        var downloadDir = Path.Combine(_tempRoot, "dl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(cacheDir);
        Directory.CreateDirectory(downloadDir);

        var options = new CatalogClientOptions
        {
            BaseUrl = new Uri("https://example.invalid/v3/winget/"),
            CacheDirectory = cacheDir,
            MaxRootBytes = maxRootBytes,
            TestPublicKeyPem = publicKeyPem
        };

        var client = new CatalogClient(options, handler);
        var downloadService = new FakeDownloadService(downloadHandler ?? (_ => OperationResult.Ok()));
        var processRunner = new FakeProcessRunner(processHandler ?? (_ => new ProcessRunResult(0, "", "", false)));
        var elevationService = new FakeElevationService(elevationHandler);
        var verifier = productVerifier ?? new FakeProductVerifier((_, _, _, _) => true);

        var installer = new CatalogPackageInstaller(downloadService, processRunner, elevationService, verifier);
        var env = new FakeExecutionEnvironment(phase, architecture);
        var orchestrator = new CatalogOrchestrator(client, installer, env, () => ["en-US"]);

        var winGet = new FakeProvider(ProviderIds.WinGet);
        var choco = new FakeProvider(ProviderIds.Chocolatey);
        var store = new FakeProvider(ProviderIds.MicrosoftStore);

        var registry = new ProviderRegistry();
        registry.Register(ProviderIds.WinGet, () => winGet);
        registry.Register(ProviderIds.Chocolatey, () => choco);
        registry.Register(ProviderIds.MicrosoftStore, () => store);

        var bootstrappers = winGetBootstrap is null
            ? null
            : new Dictionary<string, Func<IProgress<OperationProgress>?, CancellationToken, Task<OperationResult>>>(StringComparer.OrdinalIgnoreCase)
            {
                [ProviderIds.WinGet] = winGetBootstrap
            };

        var applier = new ProfilePackageApplier(
            new MultiProviderOrchestrator(registry),
            bootstrappers,
            checkNetwork: null,
            retryDelay: TimeSpan.Zero,
            networkAttempts: ProfilePackageApplier.NetworkAttempts,
            catalogApplier: orchestrator,
            executionPhase: phase,
            phaseProvider: () => phase);

        var routes = new List<string>();
        var progress = new SyncProgress(routes);

        return new TestHarness(client, orchestrator, applier, winGet, choco, store, processRunner, progress, routes);
    }

    private static Func<DownloadRequest, OperationResult> WritePayload(byte[] payload) =>
        req =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(req.DestinationPath)!);
            File.WriteAllBytes(req.DestinationPath, payload);
            return OperationResult.Ok(req.DestinationPath);
        };

    private static string Sha256Hex(byte[] data) =>
        Convert.ToHexStringLower(SHA256.HashData(data));

    private static byte[] SignBytes(ECDsa ecdsa, byte[] data) =>
        Encoding.UTF8.GetBytes(Convert.ToBase64String(
            ecdsa.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)));

    private static StubCatalogHandler CreateServingHandler(SyntheticCatalog catalog) =>
        new(request =>
        {
            var path = request.RequestUri!.AbsolutePath.TrimStart('/');
            if (path.EndsWith("root.json", StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.RootBytes);
            if (path.EndsWith("root.json.sig", StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.RootSigBytes);
            if (path.EndsWith(catalog.SearchPath, StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.SearchBrotliBytes);

            foreach (var pair in catalog.Files)
            {
                if (path.EndsWith(pair.Key, StringComparison.Ordinal))
                    return StubCatalogHandler.OkBytes(pair.Value);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

    private static SyntheticPackage SpecPkg(string id, string version, IReadOnlyList<CatalogInstaller> installers) =>
        new(id, version, installers);

    private static SyntheticPackage Pkg(string id, string version, IReadOnlyList<CatalogInstaller> installers) =>
        SpecPkg(id, version, installers);

    private static CatalogInstaller Inst(
        string architecture = "x64",
        string? scope = "machine",
        string type = "inno",
        string? nestedType = null,
        bool installable = true,
        string? uninstallableReason = null,
        string? silentArgs = "/VERYSILENT /NORESTART",
        string elevation = "unknown",
        string? sha256 = null,
        IReadOnlyList<int>? rebootCodes = null,
        IReadOnlyList<CatalogDependency>? dependencies = null,
        string? productCode = null) =>
        new()
        {
            Architecture = architecture,
            Scope = scope,
            Locale = "en-US",
            Type = type,
            NestedType = nestedType,
            NestedFiles = [],
            Url = "https://example.invalid/installer.bin",
            Sha256 = sha256 ?? new string('a', 64),
            Install = new CatalogInstallInfo
            {
                Installable = installable,
                Reason = uninstallableReason,
                SilentArgs = silentArgs,
                Source = "type-default"
            },
            Elevation = elevation,
            SuccessCodes = [0],
            RebootCodes = rebootCodes ?? [],
            Dependencies = dependencies ?? [],
            WindowsFeatures = [],
            ProductCode = productCode
        };

    private static SyntheticCatalog BuildCatalog(
        ECDsa signer,
        IReadOnlyList<SyntheticPackage> packages,
        long sequence = 1,
        int rootSchema = 3,
        string? searchPathOverride = null)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var searchEntries = new List<CatalogSearchEntry>(packages.Count);

        foreach (var pkg in packages)
        {
            var segments = pkg.Id.ToLowerInvariant().Split('.');
            var slug = $"{segments[0][0]}/{string.Join('/', segments)}";

            var versionObj = new CatalogVersion
            {
                Schema = 3,
                Id = pkg.Id,
                Version = pkg.Version,
                Installers = pkg.Installers
            };
            var versionBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(versionObj, CatalogJsonContext.Default.CatalogVersion);
            var versionSha = Sha256Hex(versionBytes);
            var detailPath = $"@versions/{pkg.Version}/app.{versionSha[..8]}.json";
            var versionFullPath = $"{slug}/{detailPath}";
            files[versionFullPath] = versionBytes;

            var archs = pkg.Installers.Select(i => i.Architecture).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var productObj = new CatalogProduct
            {
                Schema = 3,
                Id = pkg.Id,
                Source = "winget",
                Slug = slug,
                LatestVersion = pkg.Version,
                Architectures = archs,
                Package = new CatalogPackageMetadata
                {
                    Name = pkg.Id,
                    Publisher = "Example Corp",
                    DefaultLocale = "en-US"
                },
                Media = new CatalogMedia(),
                Versions =
                [
                    new CatalogVersionSummary
                    {
                        Version = pkg.Version,
                        Architectures = archs,
                        DetailPath = detailPath,
                        DetailSha256 = versionSha
                    }
                ]
            };

            var productBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(productObj, CatalogJsonContext.Default.CatalogProduct);
            var productSha = Sha256Hex(productBytes);
            var productPath = $"{slug}/app.{productSha[..8]}.json";
            files[productPath] = productBytes;

            searchEntries.Add(new CatalogSearchEntry
            {
                Id = pkg.Id,
                Name = pkg.Id,
                Publisher = "Example Corp",
                Tags = [],
                Latest = pkg.Version,
                Architectures = archs,
                Path = productPath,
                Sha256 = productSha
            });
        }

        var searchJsonBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(searchEntries, CatalogJsonContext.Default.ListCatalogSearchEntry);
        var searchBrotliBytes = CompressBrotli(searchJsonBytes);
        var searchSha = Sha256Hex(searchBrotliBytes);
        var searchPath = searchPathOverride ?? $"search/search.{searchSha[..8]}.json.br";

        var rootObj = new CatalogRoot
        {
            Schema = rootSchema,
            Sequence = sequence,
            GeneratedUtc = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero),
            UpstreamCommit = "0123456789abcdef0123456789abcdef01234567",
            Search = new CatalogSearchPointer
            {
                Path = searchPath,
                Sha256 = searchSha,
                Size = searchBrotliBytes.Length
            },
            PackageCount = packages.Count
        };

        var rootBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(rootObj, CatalogJsonContext.Default.CatalogRoot);
        var rootSigBytes = SignBytes(signer, rootBytes);

        return new SyntheticCatalog(rootBytes, rootSigBytes, searchPath, searchBrotliBytes, files);
    }

    private static byte[] CompressBrotli(byte[] input)
    {
        using var output = new MemoryStream();
        using (var brotli = new BrotliStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            brotli.Write(input, 0, input.Length);
        }

        return output.ToArray();
    }

    private sealed record SyntheticPackage(string Id, string Version, IReadOnlyList<CatalogInstaller> Installers);

    private sealed record SyntheticCatalog(
        byte[] RootBytes,
        byte[] RootSigBytes,
        string SearchPath,
        byte[] SearchBrotliBytes,
        IReadOnlyDictionary<string, byte[]> Files);

    private sealed record TestHarness(
        CatalogClient Client,
        CatalogOrchestrator Orchestrator,
        ProfilePackageApplier Applier,
        FakeProvider WinGet,
        FakeProvider Choco,
        FakeProvider Store,
        FakeProcessRunner ProcessRunner,
        SyncProgress Progress,
        List<string> Routes) : IDisposable
    {
        public void Dispose() => Client.Dispose();
    }

    private sealed class SyncProgress(List<string> routes) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value)
        {
            if (value.Stage == ProfilePackageApplier.CatalogRouteStage && !string.IsNullOrEmpty(value.Message))
                routes.Add(value.Message);
        }
    }

    private sealed class StubCatalogHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Responder { get; private set; } = responder;

        public void SetResponder(Func<HttpRequestMessage, HttpResponseMessage> responder) =>
            Responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Responder(request));
        }

        public static HttpResponseMessage OkBytes(byte[] bytes)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes)
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            return response;
        }
    }

    private sealed class FakeExecutionEnvironment(ExecutionPhase phase, string architecture) : IExecutionEnvironment
    {
        public ExecutionContextInfo GetCurrent(ExecutionPhase? explicitPhase = null) =>
            new(explicitPhase ?? phase, PrivilegeLevel.System, false, architecture);
    }

    private sealed class FakeDownloadService(Func<DownloadRequest, OperationResult> handler) : IDownloadService
    {
        public Task<OperationResult> DownloadAsync(
            DownloadRequest request,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(request));
    }

    private sealed class FakeElevationService(
        Func<string, IReadOnlyList<string>, OperationResult<ElevatedCommand>>? handler = null) : IElevationService
    {
        public Task<OperationResult<ElevatedCommand>> PrepareAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken = default)
        {
            var result = handler is not null
                ? handler(fileName, arguments)
                : OperationResults.Ok(new ElevatedCommand(fileName, arguments));
            return Task.FromResult(result);
        }
    }

    private sealed class FakeProductVerifier(Func<string?, string?, string?, PackageScope, bool> handler)
        : IInstalledProductVerifier
    {
        public bool IsInstalled(string? productCode, string? upgradeCode, string? displayName, PackageScope scope) =>
            handler(productCode, upgradeCode, displayName, scope);
    }

    private sealed class FakeProvider(string providerId) : IPackageProvider
    {
        public string ProviderId { get; } = providerId;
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
