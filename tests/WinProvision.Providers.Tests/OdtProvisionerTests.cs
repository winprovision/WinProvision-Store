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
