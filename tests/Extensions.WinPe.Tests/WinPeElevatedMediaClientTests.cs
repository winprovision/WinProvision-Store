using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe;
using WinProvision.Extensions.WinPe.Build;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeElevatedMediaClientTests
{
    private const string CliPath = @"C:\App\winprovision.exe";
    private const string IpcDir = @"C:\Users\Fulano\AppData\Local\WinProvision\winpe-ipc";

    [Fact]
    public async Task GenerateAsync_WritesRequestComputesHashReadsEventsAndAlwaysDeletesRequestFile()
    {
        var fs = new FakeBuildFileSystem();
        fs.AddFile(CliPath, [1, 2, 3]);

        string? capturedRequestPath = null;
        string? capturedSha = null;
        string? capturedCancelPath = null;
        var reported = new List<OperationProgress>();

        var elevation = new FakeElevationService((file, args) =>
        {
            Assert.Equal(CliPath, file);
            Assert.Equal("winpe", args[0]);
            Assert.Equal("generate", args[1]);
            capturedRequestPath = args[3];
            capturedSha = args[5];
            capturedCancelPath = args[7];
            return OperationResults.Ok(new ElevatedCommand(@"C:\App\Tools\gsudo\win-x64\gsudo.exe", args));
        });

        var runner = new FakeProcessRunner(options =>
        {
            // Confere que o arquivo de pedido existe no momento da execução e bate com o SHA-256 enviado.
            Assert.True(fs.FileExists(capturedRequestPath!));
            var bytes = fs.Files[Path.GetFullPath(capturedRequestPath!)];
            Assert.Equal(capturedSha, WinPeWorkerProtocol.ComputeSha256Hex(bytes));

            options.OnStandardOutput?.Invoke(WinPeWorkerProtocol.FormatEvent(new WinPeWorkerEvent { Kind = WinPeWorkerEventKind.Ready }));
            options.OnStandardOutput?.Invoke(WinPeWorkerProtocol.FormatEvent(new WinPeWorkerEvent
            {
                Kind = WinPeWorkerEventKind.Progress,
                Progress = new OperationProgress("winpe.boot", 42, "Construindo boot.wim"),
            }));
            options.OnStandardOutput?.Invoke(WinPeWorkerProtocol.FormatEvent(new WinPeWorkerEvent
            {
                Kind = WinPeWorkerEventKind.Result,
                Status = OperationStatus.Success,
                ErrorCode = OperationErrorCode.None,
                Message = "OK",
                Result = new WinPeAutonomousMediaGenerationResult
                {
                    Target = WinPeOutputTarget.Iso,
                    OutputIsoPath = @"C:\Out\winpe.iso",
                    OutputIsoSizeBytes = 2048,
                },
            }));
            return Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, false));
        });

        var client = new WinPeElevatedMediaClient(elevation, runner, () => CliPath, IpcDir, fs);
        var result = await client.GenerateAsync(CreateRequestWithSecrets(), new SyncProgress(reported.Add));

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(@"C:\Out\winpe.iso", result.Value!.OutputIsoPath);
        Assert.Single(reported);
        Assert.Equal(42, reported[0].Percentage);

        // Pedido e cancel-file SEMPRE apagados ao final.
        Assert.False(fs.FileExists(capturedRequestPath!));
        Assert.False(fs.FileExists(capturedCancelPath!));
    }

    [Fact]
    public async Task GenerateAsync_WhenCancelled_CreatesCancelFileAndDeletesBothFilesAtEnd()
    {
        var fs = new FakeBuildFileSystem();
        fs.AddFile(CliPath, [1, 2, 3]);

        string? capturedRequestPath = null;
        string? capturedCancelPath = null;
        var cancelFileSeenByWorker = false;

        using var cts = new CancellationTokenSource();
        var elevation = new FakeElevationService((_, args) =>
        {
            capturedRequestPath = args[3];
            capturedCancelPath = args[7];
            return OperationResults.Ok(new ElevatedCommand(CliPath, args));
        });

        var runner = new FakeProcessRunner(options =>
        {
            options.OnStandardOutput?.Invoke(WinPeWorkerProtocol.FormatEvent(new WinPeWorkerEvent { Kind = WinPeWorkerEventKind.Ready }));
            cts.Cancel();
            cancelFileSeenByWorker = fs.FileExists(capturedCancelPath!);
            options.OnStandardOutput?.Invoke(WinPeWorkerProtocol.FormatEvent(new WinPeWorkerEvent
            {
                Kind = WinPeWorkerEventKind.Result,
                Status = OperationStatus.Cancelled,
                ErrorCode = OperationErrorCode.Cancelled,
                Message = "Cancelado pelo usuário.",
            }));
            return Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, false));
        });

        var client = new WinPeElevatedMediaClient(elevation, runner, () => CliPath, IpcDir, fs);
        var result = await client.GenerateAsync(CreateRequestWithSecrets(), cancellationToken: cts.Token);

        Assert.True(cancelFileSeenByWorker);
        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.Equal(OperationErrorCode.Cancelled, result.ErrorCode);
        Assert.False(fs.FileExists(capturedRequestPath!));
        Assert.False(fs.FileExists(capturedCancelPath!));
    }

    [Fact]
    public async Task GenerateAsync_WhenElevationDeniedOrProcessThrows_StillDeletesRequestFileContainingSecrets()
    {
        var fs = new FakeBuildFileSystem();
        fs.AddFile(CliPath, [1, 2, 3]);

        string? capturedRequestPath = null;
        var elevation = new FakeElevationService((_, args) =>
        {
            capturedRequestPath = args[3];
            return OperationResults.Fail<ElevatedCommand>(OperationErrorCode.ElevationRequired, "UAC recusado");
        });

        var client = new WinPeElevatedMediaClient(
            elevation,
            new FakeProcessRunner(_ => throw new InvalidOperationException("Não deveria executar")),
            () => CliPath,
            IpcDir,
            fs);

        var result = await client.GenerateAsync(CreateRequestWithSecrets());

        Assert.Equal(OperationStatus.RequiresElevation, result.Status);
        Assert.Equal(OperationErrorCode.ElevationRequired, result.ErrorCode);
        Assert.NotNull(capturedRequestPath);
        Assert.False(fs.FileExists(capturedRequestPath!));
    }

    [Fact]
    public async Task GenerateAsync_WhenIpcDirectoryIsReparsePoint_RefusesWithoutWritingRequest()
    {
        var fs = new FakeBuildFileSystem();
        fs.AddFile(CliPath, [1, 2, 3]);
        fs.AddDirectoryReparsePoint(IpcDir, @"C:\OutroLugar");

        var client = new WinPeElevatedMediaClient(
            new FakeElevationService((_, args) => OperationResults.Ok(new ElevatedCommand(CliPath, args))),
            new FakeProcessRunner(_ => throw new InvalidOperationException("Não deveria executar")),
            () => CliPath,
            IpcDir,
            fs);

        var result = await client.GenerateAsync(CreateRequestWithSecrets());

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Empty(fs.EnumerateFiles(IpcDir, recursive: true));
    }

    private static WinPeAutonomousMediaGenerationRequest CreateRequestWithSecrets() =>
        new()
        {
            Config = new WinPeAutonomousConfig
            {
                Network = new WinPeNetworkConfig
                {
                    Proxy = new WinPeProxyConfig
                    {
                        Enabled = true,
                        Url = "http://proxy.local:8080",
                        Username = "user",
                        Password = "SuperSecretProxyPassword123!",
                    },
                },
                Ffu = new WinPeFfuConfig
                {
                    Enabled = true,
                    Destination = new WinPeFfuDestinationConfig
                    {
                        Mode = WinPeFfuDestinationMode.NetworkShare,
                        UncPath = @"\\srv\backups",
                        Username = "smbuser",
                        Password = "SuperSecretSmbPassword456!",
                    },
                },
                WinPe = new WinPeImageBuildConfig { OutputTarget = WinPeOutputTarget.Iso },
            },
            Iso = new WinPeIsoTarget { OutputIsoPath = @"C:\Out\winpe.iso" },
        };

    private sealed class SyncProgress(Action<OperationProgress> onReport) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => onReport(value);
    }

    private sealed class FakeElevationService(
        Func<string, IReadOnlyList<string>, OperationResult<ElevatedCommand>> handler) : IElevationService
    {
        public Task<OperationResult<ElevatedCommand>> PrepareAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(fileName, arguments));
    }

    private sealed class FakeProcessRunner(Func<ProcessRunOptions, Task<ProcessRunResult>> handler) : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default) =>
            handler(options);
    }
}
