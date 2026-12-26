using System.Security.Cryptography;
using System.Text;
using WinProvision.Cli.Runtime;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe;
using WinProvision.Extensions.WinPe.Build;
using Xunit;

namespace WinProvision.Cli.Tests;

public sealed class WinPeGenerateWorkerTests
{
    private const string RequestPath = @"C:\Users\Fulano\AppData\Local\WinProvision\winpe-ipc\req.json";
    private const string CancelPath = @"C:\Users\Fulano\AppData\Local\WinProvision\winpe-ipc\cancel.flag";

    [Fact]
    public async Task RunAsync_ReadsRequestOnceVerifiesSha256AndEmitsSingleLineJsonEvents()
    {
        var fs = new InMemoryWorkerFileSystem();
        var request = new WinPeAutonomousMediaGenerationRequest
        {
            Config = new WinPeAutonomousConfig
            {
                WinPe = new WinPeImageBuildConfig { OutputTarget = WinPeOutputTarget.Iso },
            },
            Iso = new WinPeIsoTarget { OutputIsoPath = @"C:\Out\winpe.iso" },
        };
        var bytes = WinPeWorkerProtocol.SerializeRequestToUtf8Bytes(request);
        var sha = WinPeWorkerProtocol.ComputeSha256Hex(bytes);
        fs.Files[RequestPath] = bytes;

        var generator = new FakeGenerator((req, progress, _) =>
        {
            Assert.Equal(@"C:\Out\winpe.iso", req.Iso?.OutputIsoPath);
            progress?.Report(new OperationProgress("winpe.boot", 30, "Construindo"));
            progress?.Report(new OperationProgress("winpe.done", 100, "Concluído"));
            return Task.FromResult(OperationResults.Ok(new WinPeAutonomousMediaGenerationResult
            {
                Target = WinPeOutputTarget.Iso,
                OutputIsoPath = @"C:\Out\winpe.iso",
                OutputIsoSizeBytes = 1234,
            }, "ISO pronta."));
        });

        using var output = new StringWriter();
        var exitCode = await WinPeGenerateWorker.RunAsync(
            ["--request", RequestPath, "--request-sha256", sha, "--cancel-file", CancelPath],
            generator,
            isElevated: true,
            output,
            fileSystem: fs,
            cancelPollInterval: TimeSpan.FromMilliseconds(20));

        Assert.Equal(0, exitCode);
        Assert.Equal(1, fs.ReadCount);

        var lines = output.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, lines.Length);

        var events = lines.Select(WinPeWorkerProtocol.TryParseEvent).ToList();
        Assert.All(events, e => Assert.NotNull(e));
        Assert.Equal(WinPeWorkerEventKind.Ready, events[0]!.Kind);
        Assert.Equal(WinPeWorkerEventKind.Progress, events[1]!.Kind);
        Assert.Equal(30, events[1]!.Progress!.Percentage);
        Assert.Equal(WinPeWorkerEventKind.Progress, events[2]!.Kind);
        Assert.Equal(WinPeWorkerEventKind.Result, events[3]!.Kind);
        Assert.Equal(OperationStatus.Success, events[3]!.Status);
        Assert.Equal(@"C:\Out\winpe.iso", events[3]!.Result!.OutputIsoPath);
    }

    [Fact]
    public async Task RunAsync_WhenSha256Mismatches_AbortsBeforeDeserializing()
    {
        var fs = new InMemoryWorkerFileSystem();
        // Conteúdo propositalmente inválido como JSON: prova que o SHA-256 é conferido ANTES de desserializar.
        fs.Files[RequestPath] = Encoding.UTF8.GetBytes("{nao-eh-json-valido!!!");
        var wrongSha = new string('a', 64);

        var called = false;
        var generator = new FakeGenerator((_, _, _) =>
        {
            called = true;
            return Task.FromResult(OperationResults.Fail<WinPeAutonomousMediaGenerationResult>(OperationErrorCode.Unknown, "erro"));
        });

        using var output = new StringWriter();
        var exitCode = await WinPeGenerateWorker.RunAsync(
            ["--request", RequestPath, "--request-sha256", wrongSha, "--cancel-file", CancelPath],
            generator,
            isElevated: true,
            output,
            fileSystem: fs);

        Assert.Equal(2, exitCode);
        Assert.False(called);
        Assert.Equal(1, fs.ReadCount);

        var ev = WinPeWorkerProtocol.TryParseEvent(output.ToString().Trim());
        Assert.NotNull(ev);
        Assert.Equal(WinPeWorkerEventKind.Result, ev.Kind);
        Assert.Equal(OperationErrorCode.HashMismatch, ev.ErrorCode);
    }

    [Fact]
    public async Task RunAsync_WhenNotElevated_ReturnsElevationRequiredWithoutReadingRequest()
    {
        var fs = new InMemoryWorkerFileSystem();
        fs.Files[RequestPath] = "{}"u8.ToArray();

        using var output = new StringWriter();
        var exitCode = await WinPeGenerateWorker.RunAsync(
            ["--request", RequestPath, "--request-sha256", new string('0', 64), "--cancel-file", CancelPath],
            new FakeGenerator((_, _, _) => throw new InvalidOperationException()),
            isElevated: false,
            output,
            fileSystem: fs);

        Assert.Equal(2, exitCode);
        Assert.Equal(0, fs.ReadCount);
        var ev = WinPeWorkerProtocol.TryParseEvent(output.ToString().Trim());
        Assert.NotNull(ev);
        Assert.Equal(OperationStatus.RequiresElevation, ev.Status);
        Assert.Equal(OperationErrorCode.ElevationRequired, ev.ErrorCode);
    }

    [Fact]
    public async Task RunAsync_WhenCancelFileAppears_CancelsGenerationAndEmitsCancelledResult()
    {
        var fs = new InMemoryWorkerFileSystem();
        var request = new WinPeAutonomousMediaGenerationRequest();
        var bytes = WinPeWorkerProtocol.SerializeRequestToUtf8Bytes(request);
        fs.Files[RequestPath] = bytes;
        var sha = WinPeWorkerProtocol.ComputeSha256Hex(bytes);

        var generator = new FakeGenerator(async (_, _, ct) =>
        {
            fs.Files[CancelPath] = [1];
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return OperationResults.Ok(new WinPeAutonomousMediaGenerationResult());
        });

        using var output = new StringWriter();
        var exitCode = await WinPeGenerateWorker.RunAsync(
            ["--request", RequestPath, "--request-sha256", sha, "--cancel-file", CancelPath],
            generator,
            isElevated: true,
            output,
            fileSystem: fs,
            cancelPollInterval: TimeSpan.FromMilliseconds(20));

        Assert.Equal(0, exitCode);
        var lines = output.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var last = WinPeWorkerProtocol.TryParseEvent(lines[^1]);
        Assert.NotNull(last);
        Assert.Equal(WinPeWorkerEventKind.Result, last.Kind);
        Assert.Equal(OperationStatus.Cancelled, last.Status);
        Assert.Equal(OperationErrorCode.Cancelled, last.ErrorCode);
    }

    [Fact]
    public async Task RunAsync_NeverLeaksProxyOrSmbPasswordsInOutput()
    {
        const string proxySecret = "ProxyPass_987654!";
        const string smbSecret = "SmbPass_123456!";

        var fs = new InMemoryWorkerFileSystem();
        var request = new WinPeAutonomousMediaGenerationRequest
        {
            Config = new WinPeAutonomousConfig
            {
                Network = new WinPeNetworkConfig
                {
                    Proxy = new WinPeProxyConfig { Enabled = true, Url = "http://proxy:8080", Username = "u", Password = proxySecret },
                },
                Ffu = new WinPeFfuConfig
                {
                    Enabled = true,
                    Destination = new WinPeFfuDestinationConfig
                    {
                        Mode = WinPeFfuDestinationMode.NetworkShare,
                        UncPath = @"\\srv\share",
                        Username = "smb",
                        Password = smbSecret,
                    },
                },
            },
        };
        var bytes = WinPeWorkerProtocol.SerializeRequestToUtf8Bytes(request);
        fs.Files[RequestPath] = bytes;
        var sha = WinPeWorkerProtocol.ComputeSha256Hex(bytes);

        var generator = new FakeGenerator((_, progress, _) =>
        {
            progress?.Report(new OperationProgress("winpe.net", 50, $"Falha com proxy password={proxySecret} e smb {smbSecret}"));
            return Task.FromResult(OperationResults.Fail<WinPeAutonomousMediaGenerationResult>(
                OperationErrorCode.Unknown,
                $"Erro contendo {proxySecret} e {smbSecret}"));
        });

        using var output = new StringWriter();
        await WinPeGenerateWorker.RunAsync(
            ["--request", RequestPath, "--request-sha256", sha, "--cancel-file", CancelPath],
            generator,
            isElevated: true,
            output,
            fileSystem: fs);

        var fullOutput = output.ToString();
        Assert.DoesNotContain(proxySecret, fullOutput, StringComparison.Ordinal);
        Assert.DoesNotContain(smbSecret, fullOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void WorkerProtocol_WhenJsonOmitsOptionalProperties_PreservesDefaultValues()
    {
        var partialJson = """{"config":{"schemaVersion":1,"mediaId":"11111111-2222-3333-4444-555555555555"}}"""u8.ToArray();
        var sha = WinPeWorkerProtocol.ComputeSha256Hex(partialJson);

        var parsed = WinPeWorkerProtocol.VerifyAndDeserializeRequest(partialJson, sha);

        Assert.True(parsed.IsSuccess, parsed.Message);
        Assert.Equal("pt-BR", parsed.Value!.Config.Locale.Language);
        Assert.Equal(512, parsed.Value.Config.WinPe.ScratchSpaceMb);
        Assert.True(parsed.Value.Config.WinPe.IncludePortugueseLangPack);
    }

    private sealed class FakeGenerator(
        Func<WinPeAutonomousMediaGenerationRequest, IProgress<OperationProgress>?, CancellationToken, Task<OperationResult<WinPeAutonomousMediaGenerationResult>>> handler)
        : IWinPeAutonomousMediaGenerator
    {
        public Task<OperationResult<WinPeAutonomousMediaGenerationResult>> GenerateAsync(
            WinPeAutonomousMediaGenerationRequest request,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            handler(request, progress, cancellationToken);
    }

    private sealed class InMemoryWorkerFileSystem : IWinPeBuildFileSystem
    {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int ReadCount { get; private set; }

        public bool FileExists(string path) => Files.ContainsKey(path);
        public bool DirectoryExists(string path) => false;
        public bool IsReparsePoint(string path) => false;
        public bool IsDirectoryEmpty(string path) => true;
        public long GetFileLength(string path) => Files[path].Length;
        public void CreateDirectory(string path) { }
        public void DeleteDirectory(string path, bool recursive) { }
        public void DeleteFile(string path) => Files.Remove(path);
        public IReadOnlyList<string> EnumerateFiles(string directoryPath, bool recursive = false) => [];
        public IReadOnlyList<string> EnumerateDirectories(string directoryPath) => [];
        public Task CopyFileAsync(string sourcePath, string destinationPath, bool overwrite, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void MoveFile(string sourcePath, string destinationPath, bool overwrite) { }

        public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken = default)
        {
            ReadCount++;
            return Task.FromResult(Files[path].ToArray());
        }

        public Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
        {
            Files[path] = content.ToArray();
            return Task.CompletedTask;
        }

        public Task WriteAllTextAsync(string path, string content, Encoding encoding, CancellationToken cancellationToken = default)
        {
            Files[path] = encoding.GetBytes(content);
            return Task.CompletedTask;
        }

        public Task<string> ComputeSha256HexAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(Convert.ToHexString(SHA256.HashData(Files[path])).ToLowerInvariant());
    }
}
