using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using WinProvision.Contracts.Download;
using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.Storage;
using WinProvision.Providers.WinProvisionCatalog.Installer;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class CatalogV3InstallerTests : IDisposable
{
    private readonly string _tempRoot;

    public CatalogV3InstallerTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "WinProvisionCatalogTests", Guid.NewGuid().ToString("N"));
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

    [Fact]
    public async Task DownloadHashFailureNeverExecutesInstaller()
    {
        var download = new FakeDownloadService(_ =>
            OperationResult.Fail(OperationErrorCode.HashMismatch, "SHA-256 divergente no DownloadService."));
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(0, "", "", false));
        var elevation = new FakeElevationService();
        var installer = new CatalogPackageInstaller(download, runner, elevation);

        var bytes = "fake-installer"u8.ToArray();
        var request = CreateRequest(
            Candidate(type: "exe", sha256: Sha256Hex(bytes), silentArgs: "/S"));

        var result = await installer.InstallAsync(request);

        Assert.False(result.IsSuccess);
        Assert.False(result.StartedInstaller);
        Assert.True(result.FallbackAllowed);
        Assert.Equal(OperationErrorCode.HashMismatch, result.ErrorCode);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task LocalDiskHashTamperingAfterDownloadNeverExecutesInstaller()
    {
        var expectedBytes = "expected-clean-binary"u8.ToArray();
        var tamperedBytes = "tampered-evil-binary"u8.ToArray();

        var download = new FakeDownloadService(req =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(req.DestinationPath)!);
            File.WriteAllBytes(req.DestinationPath, tamperedBytes);
            return OperationResult.Ok(req.DestinationPath);
        });
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(0, "", "", false));
        var elevation = new FakeElevationService();
        var installer = new CatalogPackageInstaller(download, runner, elevation);

        var request = CreateRequest(
            Candidate(type: "exe", sha256: Sha256Hex(expectedBytes), silentArgs: "/S"));

        var result = await installer.InstallAsync(request);

        Assert.False(result.IsSuccess);
        Assert.False(result.StartedInstaller);
        Assert.True(result.FallbackAllowed);
        Assert.Equal(OperationErrorCode.HashMismatch, result.ErrorCode);
        Assert.Empty(runner.Calls);
    }

    [Theory]
    [InlineData("exe")]
    [InlineData("inno")]
    [InlineData("nullsoft")]
    [InlineData("burn")]
    public async Task DirectExecutablesRunWithoutCmdAndPreserveArgumentOrder(string type)
    {
        var payload = "binary-payload"u8.ToArray();
        var sha = Sha256Hex(payload);
        var download = CreateSuccessfulDownload(payload);
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(0, "ok", "", false));
        var elevation = new FakeElevationService();
        var installer = new CatalogPackageInstaller(download, runner, elevation);

        var candidate = Candidate(
            type: type,
            sha256: sha,
            silentArgs: "/VERYSILENT /NORESTART",
            customArgs: "/DIR=\"C:\\Program Files\\My App\"",
            elevation: "prohibited");

        var request = CreateRequest(candidate, profileCustomArgs: "--profile-flag \"with space\"");

        var result = await installer.InstallAsync(request);

        Assert.True(result.IsSuccess, result.Reason);
        Assert.Equal(CatalogInstallStatus.Success, result.Status);
        Assert.True(result.StartedInstaller);
        Assert.False(result.FallbackAllowed);
        Assert.Single(runner.Calls);

        var call = runner.Calls[0];
        Assert.DoesNotContain("cmd.exe", call.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("powershell", call.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(".exe", call.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            [
                "/VERYSILENT",
                "/NORESTART",
                "/DIR=C:\\Program Files\\My App",
                "--profile-flag",
                "with space"
            ],
            call.Arguments);
    }

    [Fact]
    public async Task MsiAndWixInvokeMsiexecDirectlyWithoutCmdAndOrderArgs()
    {
        var payload = "msi-payload"u8.ToArray();
        var sha = Sha256Hex(payload);
        var download = CreateSuccessfulDownload(payload);
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(0, "", "", false));
        var elevation = new FakeElevationService();
        var installer = new CatalogPackageInstaller(download, runner, elevation);

        var candidate = Candidate(
            type: "msi",
            sha256: sha,
            silentArgs: "/quiet /norestart",
            customArgs: "ALLUSERS=1",
            elevation: "required");

        var request = CreateRequest(candidate, profileCustomArgs: "TRANSFORMS=\"custom.mst\"");

        var result = await installer.InstallAsync(request);

        Assert.True(result.IsSuccess, result.Reason);
        Assert.Single(runner.Calls);

        var call = runner.Calls[0];
        var expectedMsiexec = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
        Assert.Equal(expectedMsiexec, call.FileName);
        Assert.DoesNotContain("cmd.exe", call.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("/i", call.Arguments[0]);
        Assert.EndsWith(".msi", call.Arguments[1], StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            ["/quiet", "/norestart", "ALLUSERS=1", "TRANSFORMS=custom.mst"],
            call.Arguments.Skip(2).ToArray());
    }

    [Fact]
    public async Task ElevationRequiredRoutesThroughIElevationServiceAndRefusalDisablesFallback()
    {
        var payload = "elevated-payload"u8.ToArray();
        var download = CreateSuccessfulDownload(payload);
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(0, "", "", false));
        var refusedElevation = new FakeElevationService((_, _) =>
            OperationResults.Fail<ElevatedCommand>(
                OperationErrorCode.ElevationRequired,
                "Permissão UAC recusada pelo usuário."));
        var installer = new CatalogPackageInstaller(download, runner, refusedElevation);

        var request = CreateRequest(
            Candidate(type: "exe", sha256: Sha256Hex(payload), silentArgs: "/S", elevation: "required"));

        var result = await installer.InstallAsync(request);

        Assert.False(result.IsSuccess);
        Assert.False(result.StartedInstaller);
        Assert.False(result.FallbackAllowed);
        Assert.Equal(OperationErrorCode.ElevationRequired, result.ErrorCode);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task RefusedUacAtTheElevatorIsNotAFailureWithFallback()
    {
        var payload = "elevated-payload"u8.ToArray();
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(999, "", "", false));
        var elevation = new FakeElevationService((file, args) =>
            OperationResults.Ok(new ElevatedCommand("C:\\Tools\\WinProvision Elevator.exe", [file, .. args])));
        var installer = new CatalogPackageInstaller(CreateSuccessfulDownload(payload), runner, elevation);

        var result = await installer.InstallAsync(CreateRequest(
            Candidate(type: "exe", sha256: Sha256Hex(payload), silentArgs: "/S", elevation: "required"),
            phase: ExecutionPhase.Interactive, allowElevation: true));

        Assert.Equal(OperationErrorCode.ElevationRequired, result.ErrorCode);
        Assert.False(result.FallbackAllowed);
        Assert.Single(runner.Calls);
    }

    [Fact]
    public async Task ElevationCancelledByUserMarksCancelledWithoutFallback()
    {
        var payload = "elevated-payload"u8.ToArray();
        var download = CreateSuccessfulDownload(payload);
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(0, "", "", false));
        var cancelledElevation = new FakeElevationService((_, _) =>
            OperationResults.Cancelled<ElevatedCommand>("Prompt UAC cancelado."));
        var installer = new CatalogPackageInstaller(download, runner, cancelledElevation);

        var request = CreateRequest(
            Candidate(type: "exe", sha256: Sha256Hex(payload), silentArgs: "/S", elevation: "required"));

        var result = await installer.InstallAsync(request);

        Assert.Equal(CatalogInstallStatus.Cancelled, result.Status);
        Assert.False(result.StartedInstaller);
        Assert.False(result.FallbackAllowed);
        Assert.Equal(OperationErrorCode.Cancelled, result.ErrorCode);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task ElevationRequiredUsesWrappedCommandFromElevationService()
    {
        var payload = "elevated-payload"u8.ToArray();
        var download = CreateSuccessfulDownload(payload);
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(0, "", "", false));
        var wrappedElevation = new FakeElevationService((file, args) =>
            OperationResults.Ok(new ElevatedCommand("C:\\Tools\\elevator.exe", [file, .. args])));
        var installer = new CatalogPackageInstaller(download, runner, wrappedElevation);

        var request = CreateRequest(
            Candidate(type: "exe", sha256: Sha256Hex(payload), silentArgs: "/S", elevation: "required"),
            phase: ExecutionPhase.Interactive,
            allowElevation: true);

        var result = await installer.InstallAsync(request);

        Assert.True(result.IsSuccess);
        Assert.Single(runner.Calls);
        Assert.Equal("C:\\Tools\\elevator.exe", runner.Calls[0].FileName);
        Assert.EndsWith("installer.exe", runner.Calls[0].Arguments[0], StringComparison.OrdinalIgnoreCase);
        Assert.Equal("/S", runner.Calls[0].Arguments[1]);
    }

    [Theory]
    [InlineData(ExecutionPhase.FirstLogon, true)]
    [InlineData(ExecutionPhase.Interactive, false)]
    public async Task DisallowedElevationRejectsRequiredInstallerBeforeDownloadOrExecution(
        ExecutionPhase phase,
        bool allowElevationFlag)
    {
        var downloadCalled = false;
        var download = new FakeDownloadService(_ =>
        {
            downloadCalled = true;
            return OperationResult.Ok();
        });
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(0, "", "", false));
        var elevation = new FakeElevationService();
        var installer = new CatalogPackageInstaller(download, runner, elevation);

        var request = CreateRequest(
            Candidate(type: "exe", sha256: new string('a', 64), silentArgs: "/S", elevation: "required"),
            phase: phase,
            allowElevation: allowElevationFlag);

        var result = await installer.InstallAsync(request);

        Assert.Equal(CatalogInstallStatus.FallbackToWinGet, result.Status);
        Assert.False(result.StartedInstaller);
        Assert.True(result.FallbackAllowed);
        Assert.Equal(OperationErrorCode.ElevationRequired, result.ErrorCode);
        Assert.False(downloadCalled);
        Assert.Empty(runner.Calls);
        Assert.Empty(elevation.Calls);
    }

    [Fact]
    public async Task CustomSuccessCodesAreAcceptedAsSuccess()
    {
        var payload = "payload"u8.ToArray();
        var installer = new CatalogPackageInstaller(
            CreateSuccessfulDownload(payload),
            new FakeProcessRunner(_ => new ProcessRunResult(200, "", "", false)),
            new FakeElevationService());

        var request = CreateRequest(
            Candidate(type: "exe", sha256: Sha256Hex(payload), silentArgs: "/S", successCodes: [200]));

        var result = await installer.InstallAsync(request);

        Assert.True(result.IsSuccess);
        Assert.Equal(CatalogInstallStatus.Success, result.Status);
        Assert.False(result.RebootRequired);
        Assert.Equal(200, result.ExitCode);
        Assert.True(result.StartedInstaller);
    }

    [Theory]
    [InlineData("msi", 3010, new[] { 1641, 3010 })]
    [InlineData("msi", 1641, new[] { 1641, 3010 })]
    [InlineData("inno", 8, new[] { 8 })]
    [InlineData("inno", 8, new int[0])]
    [InlineData("exe", 3010, new[] { 3010 })]
    public async Task RebootCodesReturnSuccessWithRebootRequired(string type, int exitCode, int[] rebootCodes)
    {
        var payload = "payload"u8.ToArray();
        var installer = new CatalogPackageInstaller(
            CreateSuccessfulDownload(payload),
            new FakeProcessRunner(_ => new ProcessRunResult(exitCode, "", "", false)),
            new FakeElevationService());

        var request = CreateRequest(
            Candidate(type: type, sha256: Sha256Hex(payload), silentArgs: "/quiet", rebootCodes: rebootCodes));

        var result = await installer.InstallAsync(request);

        Assert.True(result.IsSuccess);
        Assert.Equal(CatalogInstallStatus.RebootRequired, result.Status);
        Assert.True(result.RebootRequired);
        Assert.True(result.StartedInstaller);
        Assert.False(result.FallbackAllowed);
        Assert.Equal(exitCode, result.ExitCode);
    }

    [Fact]
    public async Task MsiExitCode1638AlreadyInstalledFailsWithoutFallback()
    {
        var payload = "msi-payload"u8.ToArray();
        var installer = new CatalogPackageInstaller(
            CreateSuccessfulDownload(payload),
            new FakeProcessRunner(_ => new ProcessRunResult(1638, "", "", false)),
            new FakeElevationService());

        var request = CreateRequest(
            Candidate(type: "msi", sha256: Sha256Hex(payload), silentArgs: "/quiet /norestart"));

        var result = await installer.InstallAsync(request);

        Assert.False(result.IsSuccess);
        Assert.Equal(CatalogInstallStatus.Failed, result.Status);
        Assert.True(result.StartedInstaller);
        Assert.False(result.FallbackAllowed);
        Assert.Equal(OperationErrorCode.ProcessNonZeroExit, result.ErrorCode);
        Assert.Equal(1638, result.ExitCode);
    }

    [Fact]
    public async Task NonZeroExitCodeAfterStartFailsWithoutFallback()
    {
        var payload = "exe-payload"u8.ToArray();
        var installer = new CatalogPackageInstaller(
            CreateSuccessfulDownload(payload),
            new FakeProcessRunner(_ => new ProcessRunResult(1603, "", "fatal error", false)),
            new FakeElevationService());

        var request = CreateRequest(
            Candidate(type: "exe", sha256: Sha256Hex(payload), silentArgs: "/S"));

        var result = await installer.InstallAsync(request);

        Assert.False(result.IsSuccess);
        Assert.Equal(CatalogInstallStatus.Failed, result.Status);
        Assert.True(result.StartedInstaller);
        Assert.False(result.FallbackAllowed);
        Assert.Equal(OperationErrorCode.ProcessNonZeroExit, result.ErrorCode);
        Assert.Equal(1603, result.ExitCode);
    }

    [Fact]
    public async Task CancellationDuringProcessExecutionDisablesFallback()
    {
        var payload = "exe-payload"u8.ToArray();
        using var cts = new CancellationTokenSource();
        var runner = new FakeProcessRunner(_ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });
        var installer = new CatalogPackageInstaller(
            CreateSuccessfulDownload(payload),
            runner,
            new FakeElevationService());

        var request = CreateRequest(
            Candidate(type: "exe", sha256: Sha256Hex(payload), silentArgs: "/S"));

        var result = await installer.InstallAsync(request, cancellationToken: cts.Token);

        Assert.False(result.IsSuccess);
        Assert.Equal(CatalogInstallStatus.Cancelled, result.Status);
        Assert.True(result.StartedInstaller);
        Assert.False(result.FallbackAllowed);
        Assert.Equal(OperationErrorCode.Cancelled, result.ErrorCode);
    }

    [Fact]
    public async Task ValidZipExtractsAndExecutesNestedInstaller()
    {
        var zipPath = Path.Combine(_tempRoot, "valid.zip");
        CreateZip(zipPath, ("sub/setup.exe", "nested-exe-bytes"u8.ToArray()));
        var zipBytes = File.ReadAllBytes(zipPath);

        var runner = new FakeProcessRunner(opts =>
        {
            Assert.True(File.Exists(opts.FileName));
            return new ProcessRunResult(0, "", "", false);
        });

        var installer = new CatalogPackageInstaller(
            CreateSuccessfulDownload(zipBytes),
            runner,
            new FakeElevationService());

        var request = CreateRequest(
            Candidate(
                type: "zip",
                nestedType: "inno",
                nestedFiles: [new CatalogNestedFileCandidate("sub/setup.exe")],
                sha256: Sha256Hex(zipBytes),
                silentArgs: "/VERYSILENT"));

        var result = await installer.InstallAsync(request);

        Assert.True(result.IsSuccess, result.Reason);
        Assert.Single(runner.Calls);
        Assert.EndsWith(Path.Combine("sub", "setup.exe"), runner.Calls[0].FileName, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["/VERYSILENT"], runner.Calls[0].Arguments);
    }

    [Theory]
    [InlineData("../evil.exe")]
    [InlineData("sub/../../evil.exe")]
    [InlineData("/abs/evil.exe")]
    [InlineData("C:/evil.exe")]
    [InlineData("sub\\evil.exe")]
    [InlineData("file:stream.exe")]
    public async Task MaliciousZipEntryIsRejectedWithoutWritingOutsideOrExecuting(string maliciousEntryName)
    {
        var zipPath = Path.Combine(_tempRoot, "malicious.zip");
        CreateZip(zipPath, (maliciousEntryName, "evil"u8.ToArray()));
        var zipBytes = File.ReadAllBytes(zipPath);

        var runner = new FakeProcessRunner(_ => new ProcessRunResult(0, "", "", false));
        var installer = new CatalogPackageInstaller(
            CreateSuccessfulDownload(zipBytes),
            runner,
            new FakeElevationService());

        var workSubdir = Path.Combine(_tempRoot, "isolated-work");
        var outsideSentinel = Path.Combine(_tempRoot, "evil.exe");

        var request = CreateRequest(
            Candidate(
                type: "zip",
                nestedType: "exe",
                nestedFiles: [new CatalogNestedFileCandidate("setup.exe")],
                sha256: Sha256Hex(zipBytes),
                silentArgs: "/S"),
            downloadDirectory: workSubdir);

        var result = await installer.InstallAsync(request);

        Assert.False(result.IsSuccess);
        Assert.False(result.StartedInstaller);
        Assert.False(File.Exists(outsideSentinel));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public void SafeZipExtractorRejectsUnixSymlinkAndByteBomb()
    {
        var symlinkZip = Path.Combine(_tempRoot, "symlink.zip");
        using (var archive = ZipFile.Open(symlinkZip, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("link.exe");
            entry.ExternalAttributes = unchecked((int)(0xA1FFu << 16));
            using var stream = entry.Open();
            stream.Write("target"u8);
        }

        var extractor = new SafeZipExtractor(maxEntries: 10, maxTotalUncompressedBytes: 32);
        var symlinkRes = extractor.Extract(symlinkZip, Path.Combine(_tempRoot, "out-sym"));
        Assert.False(symlinkRes.IsSuccess);
        Assert.Contains("simbólico", symlinkRes.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var bombZip = Path.Combine(_tempRoot, "bomb.zip");
        CreateZip(bombZip, ("big.bin", new byte[128]));

        var bombRes = extractor.Extract(bombZip, Path.Combine(_tempRoot, "out-bomb"));
        Assert.False(bombRes.IsSuccess);
        Assert.Contains("limite", bombRes.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(Path.Combine(_tempRoot, "out-bomb")));
    }

    [Fact]
    public void DependencyResolverProducesTopologicalOrderAndDetectsCycles()
    {
        var graph = new Dictionary<string, CatalogDependencyNode>(StringComparer.OrdinalIgnoreCase)
        {
            ["A"] = new("A", Dependencies: [new("B", "1.0"), new("C", "1.0")]),
            ["B"] = new("B", Dependencies: [new("C", "2.0")]),
            ["C"] = new("C", Dependencies: [])
        };

        var ok = CatalogDependencyResolver.Resolve(["A"], id => graph.GetValueOrDefault(id));

        Assert.True(ok.IsSuccess, ok.Reason);
        Assert.Equal(["C", "B", "A"], ok.OrderedNodes.Select(n => n.Id).ToArray());
        Assert.Equal("2.0", ok.OrderedNodes[0].MinVersion);

        var cyclicGraph = new Dictionary<string, CatalogDependencyNode>(StringComparer.OrdinalIgnoreCase)
        {
            ["A"] = new("A", Dependencies: [new("B")]),
            ["B"] = new("B", Dependencies: [new("A")])
        };

        var cycle = CatalogDependencyResolver.Resolve(["A"], id => cyclicGraph.GetValueOrDefault(id));

        Assert.False(cycle.IsSuccess);
        Assert.Equal(CatalogDependencyResolutionFailure.CycleDetected, cycle.Failure);
        Assert.Equal(["A", "B", "A"], cycle.CyclePath);
    }

    [Fact]
    public async Task RegistryVerificationControlsPostInstallOutcome()
    {
        var payload = "msi-payload"u8.ToArray();
        const string productCode = "{2B7B8C5E-1A2B-4C3D-9E4F-1234567890AB}";
        var candidate = Candidate(
            type: "msi",
            sha256: Sha256Hex(payload),
            silentArgs: "/quiet",
            productCode: productCode,
            scope: "machine",
            rebootCodes: [3010]);

        // 1. Presente no registro + código 0 -> Sucesso
        var presentInstaller = new CatalogPackageInstaller(
            CreateSuccessfulDownload(payload),
            new FakeProcessRunner(_ => new ProcessRunResult(0, "", "", false)),
            new FakeElevationService(),
            new FakeProductVerifier((pc, _, _, scope) => pc == productCode && scope == PackageScope.Machine));

        var presentResult = await presentInstaller.InstallAsync(CreateRequest(candidate));
        Assert.True(presentResult.IsSuccess);
        Assert.Equal(CatalogInstallStatus.Success, presentResult.Status);

        // 2. Ausente no registro + código 0 (sem RebootRequired) -> Falha sem reserva
        var absentInstaller = new CatalogPackageInstaller(
            CreateSuccessfulDownload(payload),
            new FakeProcessRunner(_ => new ProcessRunResult(0, "", "", false)),
            new FakeElevationService(),
            new FakeProductVerifier((_, _, _, _) => false));

        var absentResult = await absentInstaller.InstallAsync(CreateRequest(candidate));
        Assert.False(absentResult.IsSuccess);
        Assert.Equal(CatalogInstallStatus.Failed, absentResult.Status);
        Assert.True(absentResult.StartedInstaller);
        Assert.False(absentResult.FallbackAllowed);
        Assert.Equal(OperationErrorCode.RegistryError, absentResult.ErrorCode);

        // 3. Ausente no registro + código 3010 (RebootRequired) -> Sucesso com RebootRequired = true
        var rebootInstaller = new CatalogPackageInstaller(
            CreateSuccessfulDownload(payload),
            new FakeProcessRunner(_ => new ProcessRunResult(3010, "", "", false)),
            new FakeElevationService(),
            new FakeProductVerifier((_, _, _, _) => false));

        var rebootResult = await rebootInstaller.InstallAsync(CreateRequest(candidate));
        Assert.True(rebootResult.IsSuccess);
        Assert.Equal(CatalogInstallStatus.RebootRequired, rebootResult.Status);
        Assert.True(rebootResult.RebootRequired);
        Assert.True(rebootResult.StartedInstaller);
    }

    [Fact]
    public void RegistryProductVerifierRespectsScopeAndWow6432Node()
    {
        var fakeRegistry = new FakeRegistryService();
        fakeRegistry.AddSubKey(
            RegistryHive.LocalMachine,
            RegistryView.Registry32,
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            "{WOW64-APP}");
        fakeRegistry.AddSubKey(
            RegistryHive.CurrentUser,
            RegistryView.Registry64,
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            "{USER-APP}",
            displayName: "User App");

        var verifier = new RegistryProductVerifier(fakeRegistry);

        Assert.True(verifier.IsInstalled("{WOW64-APP}", null, null, PackageScope.Machine));
        Assert.False(verifier.IsInstalled("{WOW64-APP}", null, null, PackageScope.User));
        Assert.True(verifier.IsInstalled("{USER-APP}", null, null, PackageScope.User));
        Assert.True(verifier.IsInstalled(null, null, "User App", PackageScope.Default));
        Assert.False(verifier.IsInstalled("{MISSING}", null, "User App", PackageScope.Default));
    }

    [Theory]
    [InlineData("portable", null)]
    [InlineData("msix", null)]
    [InlineData("appx", null)]
    [InlineData("font", null)]
    [InlineData("pwa", null)]
    [InlineData("zip", "portable")]
    public async Task UnsupportedDirectTypesReturnFallbackToWinGetWithoutCallingProcessRunner(
        string type,
        string? nestedType)
    {
        var downloadCalled = false;
        var download = new FakeDownloadService(_ =>
        {
            downloadCalled = true;
            return OperationResult.Ok();
        });
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(0, "", "", false));
        var elevation = new FakeElevationService();
        var installer = new CatalogPackageInstaller(download, runner, elevation);

        var request = CreateRequest(
            Candidate(type: type, nestedType: nestedType, sha256: new string('a', 64)));

        var result = await installer.InstallAsync(request);

        Assert.False(result.IsSuccess);
        Assert.Equal(CatalogInstallStatus.FallbackToWinGet, result.Status);
        Assert.False(result.StartedInstaller);
        Assert.True(result.FallbackAllowed);
        Assert.False(downloadCalled);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public void CommandLineSplitterHandlesQuotesEscapesAndRejectsUnclosedOrControlChars()
    {
        var tokens = CommandLineSplitter.Split("  /S /DIR=\"C:\\Program Files\\My App\" --flag=\"a\\\"b\"  ");
        Assert.Equal(["/S", "/DIR=C:\\Program Files\\My App", "--flag=a\"b"], tokens);

        Assert.False(CommandLineSplitter.TrySplit("/DIR=\"unclosed", out _, out _));
        Assert.False(CommandLineSplitter.TrySplit("/S\nevil", out _, out _));
        Assert.False(CommandLineSplitter.TrySplit("/S\0evil", out _, out _));
    }

    private CatalogInstallRequest CreateRequest(
        CatalogInstallerCandidate candidate,
        ExecutionPhase phase = ExecutionPhase.Interactive,
        bool allowElevation = true,
        string? profileCustomArgs = null,
        string? downloadDirectory = null) =>
        new("Example.App", "1.0.0", candidate)
        {
            Phase = phase,
            AllowElevation = allowElevation,
            ProfileCustomArgs = profileCustomArgs,
            DownloadDirectory = downloadDirectory ?? _tempRoot
        };

    private static CatalogInstallerCandidate Candidate(
        string type = "exe",
        string? nestedType = null,
        IReadOnlyList<CatalogNestedFileCandidate>? nestedFiles = null,
        string sha256 = "",
        string? silentArgs = null,
        string? customArgs = null,
        string elevation = "unknown",
        string? scope = "machine",
        string? productCode = null,
        IReadOnlyList<int>? successCodes = null,
        IReadOnlyList<int>? rebootCodes = null) =>
        new()
        {
            Index = 0,
            Architecture = "x64",
            Scope = scope,
            Type = type,
            NestedType = nestedType,
            NestedFiles = nestedFiles ?? [],
            Installable = true,
            Elevation = elevation,
            Url = "https://example.invalid/installer.bin",
            Sha256 = sha256.Length == 0 ? new string('a', 64) : sha256,
            SilentArgs = silentArgs,
            CustomArgs = customArgs,
            ProductCode = productCode,
            SuccessCodes = successCodes ?? [],
            RebootCodes = rebootCodes ?? []
        };

    private static FakeDownloadService CreateSuccessfulDownload(byte[] payload) =>
        new(req =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(req.DestinationPath)!);
            File.WriteAllBytes(req.DestinationPath, payload);
            return OperationResult.Ok(req.DestinationPath);
        });

    private static void CreateZip(string zipPath, params (string EntryName, byte[] Content)[] entries)
    {
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var (entryName, content) in entries)
        {
            var entry = archive.CreateEntry(entryName);
            using var stream = entry.Open();
            stream.Write(content);
        }
    }

    private static string Sha256Hex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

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
        public List<(string FileName, IReadOnlyList<string> Arguments)> Calls { get; } = [];

        public Task<OperationResult<ElevatedCommand>> PrepareAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken = default)
        {
            Calls.Add((fileName, arguments));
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

    private sealed class FakeRegistryService : IRegistryService
    {
        private readonly Dictionary<(RegistryHive Hive, RegistryView View, string SubKey), List<string>> _subKeys = [];
        private readonly Dictionary<(RegistryHive Hive, RegistryView View, string SubKey, string ValueName), string> _values = [];

        public void AddSubKey(
            RegistryHive hive,
            RegistryView view,
            string parentSubKey,
            string keyName,
            string? displayName = null)
        {
            var parent = (hive, view, parentSubKey);
            if (!_subKeys.TryGetValue(parent, out var list))
            {
                list = [];
                _subKeys[parent] = list;
            }

            list.Add(keyName);
            if (displayName is not null)
                _values[(hive, view, $"{parentSubKey}\\{keyName}", "DisplayName")] = displayName;
        }

        public string? GetString(RegistryHive hive, string subKey, string valueName, RegistryView view = RegistryView.Default) =>
            _values.GetValueOrDefault((hive, view, subKey, valueName));

        public void SetString(RegistryHive hive, string subKey, string valueName, string value, RegistryView view = RegistryView.Default) =>
            _values[(hive, view, subKey, valueName)] = value;

        public void SetDWord(RegistryHive hive, string subKey, string valueName, int value, RegistryView view = RegistryView.Default) =>
            _values[(hive, view, subKey, valueName)] = value.ToString(System.Globalization.CultureInfo.InvariantCulture);

        public void DeleteValue(RegistryHive hive, string subKey, string valueName, RegistryView view = RegistryView.Default) =>
            _values.Remove((hive, view, subKey, valueName));

        public IReadOnlyList<string> GetSubKeyNames(RegistryHive hive, string subKey, RegistryView view = RegistryView.Default) =>
            _subKeys.TryGetValue((hive, view, subKey), out var list) ? list : [];
    }
}
