using System.IO.Compression;
using System.Net;
using Microsoft.Win32;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Process;
using WinProvision.Providers.Provisioning.Office;
using Xunit;

namespace WinProvision.Providers.Tests;

/// <summary>BLOCO-249: remoção do Office em duas camadas, sem registro, rede nem processos reais.</summary>
public sealed class OfficeUninstallerTests : IDisposable
{
    private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\O365";
    private const string Exe = @"C:\Program Files\Common Files\Microsoft Shared\ClickToRun\OfficeClickToRun.exe";

    private readonly ProvisioningFakeRegistry _registry = new();
    private readonly string _root = Directory.CreateTempSubdirectory("wp-office-rm-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Install() => _registry.SetString(RegistryHive.LocalMachine, Uninstall, "UninstallString",
        $"\"{Exe}\" scenario=install productstoremove=O365ProPlusRetail");

    private void Remove() => _registry.DeleteValue(RegistryHive.LocalMachine, Uninstall, "UninstallString");

    private sealed class FakeSource(OperationResult<string> result) : IGetHelpCmdSource
    {
        public int Calls { get; private set; }

        public Task<OperationResult<string>> ExtractAsync(
            string directory, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(result);
        }
    }

    private OfficeUninstaller Create(FakeProcessRunner runner, IGetHelpCmdSource source, bool trusted = true) =>
        new(_registry, runner, source, isTrusted: _ => trusted, delay: (_, _) => Task.CompletedTask);

    private static ProcessRunResult Exit(int code) => new(code, "", "", false);

    private static FakeSource Tool() => new(OperationResults.Ok("GetHelpCmd.exe"));

    [Fact]
    public async Task NothingInstalledRunsNothing()
    {
        var runner = new FakeProcessRunner(_ => Exit(0));
        var source = Tool();

        var result = await Create(runner, source).UninstallAsync();

        Assert.True(result.IsSuccess);
        Assert.Contains("Nenhum Office", result.Message);
        Assert.Empty(runner.Calls);
        Assert.Equal(0, source.Calls);
    }

    [Fact]
    public async Task StandardRemovalIsEnough()
    {
        Install();
        var runner = new FakeProcessRunner(_ =>
        {
            Remove();
            return Exit(0);
        });
        var source = Tool();

        var result = await Create(runner, source).UninstallAsync();

        Assert.True(result.IsSuccess);
        var call = Assert.Single(runner.Calls);
        Assert.Equal(Exe, call.FileName);
        Assert.Equal(["scenario=install", "productstoremove=O365ProPlusRetail", "DisplayLevel=False"], call.Arguments);
        Assert.Equal(0, source.Calls);
    }

    [Theory]
    [InlineData(1)] // o desinstalador falha
    [InlineData(0)] // o desinstalador "termina", mas o Office continua
    public async Task FailedStandardRemovalFallsBackToGetHelpCmd(int standardExit)
    {
        Install();
        var runner = new FakeProcessRunner(options =>
        {
            if (options.FileName != "GetHelpCmd.exe")
                return Exit(standardExit);
            Remove();
            return Exit(0);
        });

        var result = await Create(runner, Tool()).UninstallAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(["-S", "OfficeScrubScenario", "-AcceptEula", "-OfficeVersion", "All"], runner.Calls[^1].Arguments);
    }

    [Fact]
    public async Task UnsignedUninstallerIsNeverRun()
    {
        Install();
        var runner = new FakeProcessRunner(_ => Exit(0));

        var result = await Create(runner, new FakeSource(OperationResults.Fail<string>(OperationErrorCode.HashMismatch, "recusado")), trusted: false)
            .UninstallAsync();

        Assert.Equal(OperationErrorCode.HashMismatch, result.ErrorCode);
        Assert.Contains("assinado pela Microsoft", result.Message);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task AggressiveSkipsTheStandardLayer()
    {
        Install();
        var runner = new FakeProcessRunner(_ => Exit(0));

        var result = await Create(runner, Tool()).UninstallAsync(aggressive: true);

        Assert.False(result.IsSuccess); // continua detectado
        Assert.Equal("GetHelpCmd.exe", Assert.Single(runner.Calls).FileName);
    }

    private sealed class ZipHandler(string finalUrl) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var zip = new MemoryStream();
            using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
                archive.CreateEntry("GetHelpCmd.exe");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(zip.ToArray()),
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, finalUrl),
            });
        }
    }

    [Theory]
    [InlineData("https://example.test/a.zip", true, OperationErrorCode.InvalidArgument)]
    [InlineData("http://download.microsoft.com/a.zip", true, OperationErrorCode.InvalidArgument)]
    [InlineData("https://download.microsoft.com/a.zip", false, OperationErrorCode.HashMismatch)]
    public async Task GetHelpCmdIsRefusedOutsideMicrosoftOrUnsigned(string finalUrl, bool trusted, OperationErrorCode expected)
    {
        var source = new GetHelpCmdSource(new ZipHandler(finalUrl), Path.Combine(_root, "cache"), _ => trusted);

        var result = await source.ExtractAsync(Path.Combine(_root, "out"));

        Assert.Equal(expected, result.ErrorCode);
    }

    [Fact]
    public async Task GetHelpCmdIsCachedFor60Days()
    {
        var handler = new ZipHandler("https://download.microsoft.com/a.zip");
        var cache = Path.Combine(_root, "cache");
        var source = new GetHelpCmdSource(handler, cache, _ => true);

        Assert.True((await source.ExtractAsync(Path.Combine(_root, "1"))).IsSuccess);
        Assert.True((await source.ExtractAsync(Path.Combine(_root, "2"))).IsSuccess);
        Assert.Equal(1, handler.Calls);

        File.SetLastWriteTimeUtc(Path.Combine(cache, "GetHelpCmd.zip"), DateTime.UtcNow.AddDays(-61));
        Assert.True((await source.ExtractAsync(Path.Combine(_root, "3"))).IsSuccess);
        Assert.Equal(2, handler.Calls);
    }
}
