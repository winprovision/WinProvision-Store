using System.Net;
using System.Net.Http.Headers;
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

    [Fact]
    public async Task DownloadAsyncRetriesOnceFromScratchAfterHashMismatchAndSucceeds()
    {
        var partialExistedOnSecondAttempt = true;
        var controlExistedOnSecondAttempt = true;
        var calls = 0;

        var runner = new CallbackRunner(options =>
        {
            calls++;
            var dir = options.Arguments[0]["--dir=".Length..];
            var name = options.Arguments[1]["--out=".Length..];
            var partialPath = Path.Combine(dir, name);
            var controlPath = partialPath + ".aria2";

            if (calls == 1)
            {
                File.WriteAllBytes(partialPath, [9, 9, 9, 9]);
                File.WriteAllBytes(controlPath, [0]);
            }
            else
            {
                partialExistedOnSecondAttempt = File.Exists(partialPath);
                controlExistedOnSecondAttempt = File.Exists(controlPath);
                File.WriteAllBytes(partialPath, Content);
            }

            return new ProcessRunResult(0, string.Empty, string.Empty, false);
        });

        var result = await new WindowsImageDownloader(new Tools(), runner).DownloadAsync(Image(), _dir);

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(2, calls);
        Assert.False(partialExistedOnSecondAttempt);
        Assert.False(controlExistedOnSecondAttempt);
        Assert.Equal(Content, File.ReadAllBytes(Final));
        Assert.False(File.Exists(Final + ".partial.aria2"));
    }

    [Fact]
    public async Task DownloadAsyncWithProxyUsesTempConfigWithoutPasswordInArgsOrEnvAndDeletesIt()
    {
        const string secret = "Sup3rS3cr3tProxyPass!";
        var proxyDir = Path.Combine(_dir, "proxy-conf");
        string? observedConfContent = null;
        string? observedConfPath = null;
        var proxy = new WinPeProxyConfig
        {
            Enabled = true,
            Url = "http://proxy.corp:8080",
            Username = "proxyuser",
            Password = secret,
        };

        var runner = new CallbackRunner(options =>
        {
            Assert.DoesNotContain(options.Arguments, a => a.Contains(secret, StringComparison.Ordinal));
            Assert.DoesNotContain(options.Arguments, a => a.Contains("proxyuser", StringComparison.Ordinal));
            Assert.NotNull(options.EnvironmentVariables);
            Assert.All(options.EnvironmentVariables!.Values, v => Assert.Equal(string.Empty, v));

            var confArg = Assert.Single(options.Arguments, a => a.StartsWith("--conf-path=", StringComparison.Ordinal));
            observedConfPath = confArg["--conf-path=".Length..];
            observedConfContent = File.ReadAllText(observedConfPath);

            var dir = options.Arguments[0]["--dir=".Length..];
            var name = options.Arguments[1]["--out=".Length..];
            File.WriteAllBytes(Path.Combine(dir, name), Content);
            return new ProcessRunResult(0, string.Empty, string.Empty, false);
        });

        var result = await new WindowsImageDownloader(new Tools(), runner, httpClient: null, proxy, proxyDir)
            .DownloadAsync(Image(), _dir);

        Assert.True(result.IsSuccess, result.Message);
        Assert.NotNull(observedConfContent);
        Assert.Contains("all-proxy=http://proxy.corp:8080/", observedConfContent, StringComparison.Ordinal);
        Assert.Contains("all-proxy-user=proxyuser", observedConfContent, StringComparison.Ordinal);
        Assert.Contains($"all-proxy-passwd={secret}", observedConfContent, StringComparison.Ordinal);
        Assert.NotNull(observedConfPath);
        Assert.False(File.Exists(observedConfPath));
    }

    [Fact]
    public async Task DownloadAsyncRejectsProxyUrlWithEmbeddedCredentials()
    {
        var runner = new Runner(Content);
        var proxy = new WinPeProxyConfig { Enabled = true, Url = "http://user:pass@proxy.corp:8080" };

        var result = await new WindowsImageDownloader(new Tools(), runner, httpClient: null, proxy)
            .DownloadAsync(Image(), _dir);

        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Null(runner.Last);
    }

    [Fact]
    public async Task DownloadAsyncFallsBackToHttpRangeAndResumesPartial()
    {
        byte[] full = [10, 20, 30, 40, 50, 60, 70, 80];
        var image = Image() with
        {
            SizeBytes = full.Length,
            Hash = Convert.ToHexString(SHA256.HashData(full)),
        };

        File.WriteAllBytes(Final + ".partial", full[..4]);
        RangeHeaderValue? observedRange = null;

        using var http = new HttpClient(new FakeHttpHandler(request =>
        {
            observedRange = request.Headers.Range;
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(full[4..]),
            };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(4, 7, full.Length);
            return Task.FromResult(response);
        }));

        var result = await new WindowsImageDownloader(new Tools(), new Runner([], exitCode: 22), http)
            .DownloadAsync(image, _dir);

        Assert.True(result.IsSuccess, result.Message);
        Assert.NotNull(observedRange);
        Assert.Equal(4, observedRange!.Ranges.Single().From);
        Assert.Equal(full, File.ReadAllBytes(Final));
    }

    [Fact]
    public async Task DownloadAsyncHttpFallbackRestartsAfter416AndRetriesOnHashMismatch()
    {
        var calls = 0;
        File.WriteAllBytes(Final + ".partial", [1, 2, 3]);

        using var http = new HttpClient(new FakeHttpHandler(_ =>
        {
            calls++;
            return calls switch
            {
                1 => Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable)),
                2 => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([9, 9, 9, 9]) }),
                _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Content) }),
            };
        }));

        var result = await new WindowsImageDownloader(new UnavailableTools(), new Runner([]), http)
            .DownloadAsync(Image(), _dir);

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(3, calls);
        Assert.Equal(Content, File.ReadAllBytes(Final));
    }

    [Fact]
    public async Task DownloadAsyncSanitizesProxyPasswordInHttpFallbackErrors()
    {
        const string secret = "MyHttpFallbackSecret!";
        var proxy = new WinPeProxyConfig { Enabled = true, Url = "http://proxy.corp:8080", Username = "u", Password = secret };

        using var http = new HttpClient(new FakeHttpHandler(_ =>
            throw new HttpRequestException($"Proxy error with {secret}")));

        var result = await new WindowsImageDownloader(new UnavailableTools(), new Runner([]), http, proxy)
            .DownloadAsync(Image(), _dir);

        Assert.Equal(OperationErrorCode.NetworkUnavailable, result.ErrorCode);
        Assert.DoesNotContain(secret, result.Message, StringComparison.Ordinal);
        Assert.Contains("***", result.Message, StringComparison.Ordinal);
    }

    private sealed class Tools : IToolLocator
    {
        public Task<OperationResult<ToolLocation>> ResolveAsync(string toolName, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(new ToolLocation(toolName, "1", @"C:\Tools\aria2c.exe", new string('0', 64))));
    }

    private sealed class UnavailableTools : IToolLocator
    {
        public Task<OperationResult<ToolLocation>> ResolveAsync(string toolName, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Fail<ToolLocation>(OperationErrorCode.ProviderUnavailable, "indisponível"));
    }

    private sealed class Runner(byte[] writes, int exitCode = 0) : IProcessRunner
    {
        public ProcessRunOptions? Last { get; private set; }

        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            Last = options;
            var dir = options.Arguments[0]["--dir=".Length..];
            var name = options.Arguments[1]["--out=".Length..];
            if (writes.Length > 0)
                File.WriteAllBytes(Path.Combine(dir, name), writes);
            return Task.FromResult(new ProcessRunResult(exitCode, string.Empty, string.Empty, false));
        }
    }

    private sealed class CallbackRunner(Func<ProcessRunOptions, ProcessRunResult> callback) : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default) =>
            Task.FromResult(callback(options));
    }

    private sealed class FakeHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request);
    }
}
