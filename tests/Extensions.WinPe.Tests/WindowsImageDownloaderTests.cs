using System.Security.Cryptography;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Core.Tools;
using WinProvision.Extensions.WinPe;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WindowsImageDownloaderTests : IDisposable
{
    private static readonly byte[] Content = [1, 2, 3, 4];
    private readonly string _dir = Directory.CreateTempSubdirectory("esd-test-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Final => Path.Combine(_dir, "win.esd");

    [Fact]
    public async Task DownloadAsyncVerifiesSha256()
    {
        var image = Image() with { Hash = Convert.ToHexString(SHA256.HashData(Content)) };

        var result = await new WindowsImageDownloader(new Tools(), new Runner(Content)).DownloadAsync(image, _dir);

        Assert.True(result.IsSuccess);
    }

    private static WindowsImage Image(string url = "http://dl.delivery.mp.microsoft.com/f/win.esd") =>
#pragma warning disable CA5350
        new("win.esd", "pt-br", "x64", ["Core"], Content.Length, Convert.ToHexString(SHA1.HashData(Content)), new Uri(url));
#pragma warning restore CA5350

    [Fact]
    public async Task DownloadAsyncVerifiesAndMovesIntoPlace()
    {
        var runner = new Runner(Content);

        var result = await new WindowsImageDownloader(new Tools(), runner).DownloadAsync(Image(), _dir);

        Assert.True(result.IsSuccess);
        Assert.Equal(Final, result.Value);
        Assert.Equal(Content, File.ReadAllBytes(Final));
        Assert.Contains("--continue=true", runner.Last!.Arguments);
    }

    [Fact]
    public async Task DownloadAsyncDeletesCorruptedFile()
    {
        var result = await new WindowsImageDownloader(new Tools(), new Runner([9, 9, 9, 9])).DownloadAsync(Image(), _dir);

        Assert.Equal(OperationErrorCode.HashMismatch, result.ErrorCode);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task DownloadAsyncKeepsPartialWhenAria2Fails()
    {
        var result = await new WindowsImageDownloader(new Tools(), new Runner([1], exitCode: 1)).DownloadAsync(Image(), _dir);

        Assert.Equal(OperationErrorCode.ProcessNonZeroExit, result.ErrorCode);
        Assert.True(File.Exists(Final + ".partial"));
    }

    [Fact]
    public async Task DownloadAsyncReusesVerifiedFile()
    {
        File.WriteAllBytes(Final, Content);
        var runner = new Runner(Content);

        var result = await new WindowsImageDownloader(new Tools(), runner).DownloadAsync(Image(), _dir);

        Assert.True(result.IsSuccess);
        Assert.Null(runner.Last);
    }

    [Fact]
    public async Task DownloadAsyncRefusesOtherHosts()
    {
        var runner = new Runner(Content);

        var result = await new WindowsImageDownloader(new Tools(), runner)
            .DownloadAsync(Image("http://example.com/win.esd"), _dir);

        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Null(runner.Last);
    }

    private sealed class Tools : IToolLocator
    {
        public Task<OperationResult<ToolLocation>> ResolveAsync(string toolName, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(new ToolLocation(toolName, "1", @"C:\Tools\aria2c.exe", new string('0', 64))));
    }

    private sealed class Runner(byte[] writes, int exitCode = 0) : IProcessRunner
    {
        public ProcessRunOptions? Last { get; private set; }

        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            Last = options;
            var dir = options.Arguments[0]["--dir=".Length..];
            var name = options.Arguments[1]["--out=".Length..];
            File.WriteAllBytes(Path.Combine(dir, name), writes);
            return Task.FromResult(new ProcessRunResult(exitCode, string.Empty, string.Empty, false));
        }
    }
}
