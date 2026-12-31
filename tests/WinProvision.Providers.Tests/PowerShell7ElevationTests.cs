using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.Tools;
using WinProvision.Providers.PowerShell7.Bootstrap;
using WinProvision.Providers.PowerShell7.Interop;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class PowerShell7ElevationTests
{
    [Fact]
    public async Task StandardUserIsElevatedThroughTheWorker()
    {
        var installed = false;
        var runner = new FakeProcessRunner(options =>
        {
            installed |= options.Arguments.Contains("bootstrap");
            return new ProcessRunResult(0, string.Empty, string.Empty, TimedOut: false);
        });
        var environment = new FakeExecutionEnvironment(PrivilegeLevel.StandardUser);
        var tools = new FakeToolLocator();
        tools.Tools["gsudo"] = OperationResults.Ok(new ToolLocation("gsudo", "1", @"C:\tools\gsudo.exe", new string('a', 64)));
        var elevation = new WinProvisionElevationService(environment, tools, () => true, new FixedElevationPolicy(), new ElevationCache(runner));
        var bootstrap = new PowerShell7Bootstrap(new PowerShell7Host(runner), environment,
            new FakeDownloadService(_ => OperationResult.Ok()), package: null, elevation,
            () => @"C:\app\winprovision.exe", () => installed ? @"C:\pwsh\pwsh.exe" : null);

        var result = await bootstrap.ProvisionAsync();

        Assert.True(result.IsSuccess, result.Message);
        var call = Assert.Single(runner.Calls, c => c.Arguments.Contains("bootstrap"));
        Assert.Equal(@"C:\tools\gsudo.exe", call.FileName);
        Assert.Contains(@"C:\app\winprovision.exe", call.Arguments);
        Assert.Contains("pwsh", call.Arguments);
    }

    [Fact]
    public async Task RefusedPromptIsNotWorthRetrying()
    {
        var runner = new FakeProcessRunner(_ => new ProcessRunResult(999, string.Empty, string.Empty, TimedOut: false));
        var environment = new FakeExecutionEnvironment(PrivilegeLevel.StandardUser);
        var tools = new FakeToolLocator();
        tools.Tools["gsudo"] = OperationResults.Ok(new ToolLocation("gsudo", "1", @"C:\tools\" + ElevatorCommandLine.ExecutableName, new string('a', 64)));
        var elevation = new WinProvisionElevationService(environment, tools, () => true, new FixedElevationPolicy(), new ElevationCache(runner));
        var bootstrap = new PowerShell7Bootstrap(new PowerShell7Host(runner), environment,
            new FakeDownloadService(_ => OperationResult.Ok()), package: null, elevation,
            () => @"C:\app\winprovision.exe", () => null);

        var result = await bootstrap.ProvisionAsync();

        Assert.Equal(OperationErrorCode.ElevationRequired, result.ErrorCode);
    }
}
