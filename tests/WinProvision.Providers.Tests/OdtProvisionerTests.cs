using WinProvision.Contracts.Operations;
using WinProvision.Providers.Provisioning.Office;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class OdtProvisionerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("wp-odt-").FullName;

    private string Setup => Path.Combine(_root, "setup.exe");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private OdtProvisioner Create(Func<OperationResult>? install = null, bool trusted = true) => new(
        install is null ? null : (_, _) => Task.FromResult(install()),
        candidates: [(Setup, OdtOrigin.WinGet)],
        isTrusted: _ => trusted);

    [Fact]
    public async Task PresentOdtIsReturnedWithoutInstalling()
    {
        File.WriteAllText(Setup, "x");
        var result = await Create(() => throw new InvalidOperationException()).ProvisionAsync();

        Assert.Equal(new OdtInstallation(Setup, OdtOrigin.WinGet), result.Value);
    }

    [Fact]
    public async Task MissingOdtIsInstalledAndLocatedAgain()
    {
        var result = await Create(() =>
        {
            File.WriteAllText(Setup, "x");
            return OperationResult.Ok();
        }).ProvisionAsync();

        Assert.Equal(Setup, result.Value!.SetupPath);
    }

    [Fact]
    public async Task UntrustedSetupIsNeverAccepted()
    {
        File.WriteAllText(Setup, "x");
        var odt = Create(() => OperationResult.Ok(), trusted: false);

        Assert.Null(odt.Locate());
        var result = await odt.ProvisionAsync();
        Assert.False(result.IsSuccess);
        Assert.Contains("--odt-sha256", result.Message);
    }

    [Fact]
    public async Task InstallFailureKeepsItsErrorCode()
    {
        var result = await Create(() => OperationResult.Fail(OperationErrorCode.Timeout, "lento")).ProvisionAsync();

        Assert.Equal(OperationErrorCode.Timeout, result.ErrorCode);
        Assert.Contains("lento", result.Message);
    }

    [Fact]
    public async Task WithoutHostItAsksForThePinnedSource()
    {
        var result = await Create().ProvisionAsync();

        Assert.Equal(OperationErrorCode.ProviderUnavailable, result.ErrorCode);
    }

    private OdtProvisioner WithFallback(Func<Uri, HttpResponseMessage> respond, Func<string, bool> trusted, FakeProcessRunner runner)
    {
        var target = Path.Combine(_root, "official");
        return new OdtProvisioner(
            (_, _) => Task.FromResult(OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit, "-1978335216")),
            candidates: [(Path.Combine(target, "setup.exe"), OdtOrigin.OfficialDownload)],
            isTrusted: trusted,
            official: new OdtOfficialDownload(runner, handler: new StubHandler(respond), targetDirectory: target, isTrusted: trusted));
    }

    private static FakeProcessRunner Extractor() => new(options =>
    {
        var folder = options.Arguments[1]["/extract:".Length..];
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "setup.exe"), "x");
        return new Core.Process.ProcessRunResult(0, "", "", false);
    });

    private static HttpResponseMessage Payload(Uri uri) => new(System.Net.HttpStatusCode.OK)
    {
        Content = new ByteArrayContent([1, 2, 3]),
        RequestMessage = new HttpRequestMessage(HttpMethod.Get, uri),
    };

    [Fact]
    public async Task WinGetFailureFallsBackToTheOfficialDownload()
    {
        var odt = WithFallback(Payload, _ => true, Extractor());

        var result = await odt.ProvisionAsync();

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(OdtOrigin.OfficialDownload, result.Value!.Origin);
        Assert.Equal(result.Value, odt.Locate());
        Assert.Single(Directory.EnumerateFileSystemEntries(Path.Combine(_root, "official")));
    }

    [Theory]
    [InlineData("https://example.com/odt.exe")]
    [InlineData("http://download.microsoft.com/odt.exe")]
    public async Task RedirectOutsideTheOfficialHostIsRefused(string final)
    {
        var runner = Extractor();

        var result = await WithFallback(_ => Payload(new Uri(final)), _ => true, runner).ProvisionAsync();

        Assert.False(result.IsSuccess);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task OversizedDownloadIsRefused()
    {
        var runner = Extractor();
        var result = await WithFallback(uri =>
        {
            var response = Payload(uri);
            response.Content.Headers.ContentLength = OdtOfficialDownload.MaxInstallerBytes + 1;
            return response;
        }, _ => true, runner).ProvisionAsync();

        Assert.False(result.IsSuccess);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task UnsignedInstallerIsNeverExecuted()
    {
        var runner = Extractor();

        var result = await WithFallback(Payload, _ => false, runner).ProvisionAsync();

        Assert.Equal(OperationErrorCode.HashMismatch, result.ErrorCode);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task UnsignedExtractedSetupIsRefused()
    {
        var odt = WithFallback(Payload, path => path.EndsWith("officedeploymenttool.exe", StringComparison.Ordinal), Extractor());

        var result = await odt.ProvisionAsync();

        Assert.False(result.IsSuccess);
        Assert.False(File.Exists(Path.Combine(_root, "official", "setup.exe")));
    }

    [Fact]
    public async Task NetworkFailureIsReported()
    {
        var result = await WithFallback(_ => throw new HttpRequestException("offline"), _ => true, Extractor()).ProvisionAsync();

        Assert.Equal(OperationErrorCode.NetworkUnavailable, result.ErrorCode);
        Assert.Contains("-1978335216", result.Message);
    }

    [Fact]
    public void DefaultCandidatesIncludeTheOfficialFolder()
    {
        var expected = (Path.Combine(OdtOfficialDownload.DefaultDirectory, "setup.exe"), OdtOrigin.OfficialDownload);

        Assert.Contains(expected, OdtProvisioner.DefaultCandidates(null));
    }

    private sealed class StubHandler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request.RequestUri!));
    }

    [Fact]
    public async Task InstallerWithoutSourceRunsTheLocatedSetup()
    {
        File.WriteAllText(Setup, "x");
        var runner = new FakeProcessRunner(_ => new Core.Process.ProcessRunResult(0, "", "", false));
        var installer = new OfficeInstaller(new ProvisioningFakeDownloads(), runner, _root, provisioner: Create());

        var result = await installer.InstallAsync(null, new OfficeDeploymentPlan("O365ProPlusRetail", ["pt-br"], []));

        Assert.True(result.IsSuccess, result.Message);
        var run = Assert.Single(runner.Calls);
        Assert.Equal(Setup, run.FileName);
        Assert.Equal("/configure", run.Arguments[0]);
    }
}
