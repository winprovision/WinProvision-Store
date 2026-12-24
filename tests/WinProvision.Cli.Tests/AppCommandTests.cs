using WinProvision.Cli.Runtime;
using WinProvision.Cli.Output;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Ipc;
using WinProvision.Core.Elevation;
using WinProvision.Core.Tools;
using WinProvision.Orchestration;
using Xunit;

namespace WinProvision.Cli.Tests;

public sealed class AppCommandTests
{
    [Fact]
    public async Task UpdatesOfTheOpenAppAreListed()
    {
        var (code, output) = await RunAsync(new AppReply(true, Updates: [new AppUpdate("winget", "Git.Git", "Git", "1", "2")]), "app", "updates", "--json");

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("Git.Git", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "desligada")]
    [InlineData(false, "não está aberto")]
    public async Task FailuresSayWhatToDo(bool disabled, string expected)
    {
        var (code, output) = await RunAsync(disabled ? new AppReply(false, "disabled") : null, "app", "status");

        Assert.Equal(ExitCodes.Failure, code);
        Assert.Contains(expected, output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("app")]
    [InlineData("app", "open")]
    [InlineData("app", "show", "x")]
    public async Task InvalidActionsAreUsageErrors(params string[] args) =>
        Assert.Equal(ExitCodes.Usage, (await RunAsync(null, args)).Code);

    private static async Task<(int Code, string Output)> RunAsync(AppReply? reply, params string[] args)
    {
        var registry = new ProviderRegistry();
        var root = Path.Combine(Path.GetTempPath(), "wp-app-tools-missing");
        var services = new CliServices(registry, new MultiProviderOrchestrator(registry), new NullEngines(), null,
            new ExecutionEnvironment(), root, new ToolRegistry(root, "win-x64"), null, "winprovision.exe")
        {
            AppChannel = (_, _) => Task.FromResult(reply),
        };
        var output = new StringWriter();
        return (await new CliRunner(services, output, output).RunAsync(args), output.ToString());
    }

    private sealed class NullEngines : ICliEngines
    {
        public Task<OperationResult<bool>> CheckHealthAsync(string providerId, CancellationToken cancellationToken) =>
            Task.FromResult(OperationResults.Ok(false));

        public Task<OperationResult> ProvisionAsync(string providerId, IProgress<OperationProgress>? progress, CancellationToken cancellationToken) =>
            Task.FromResult(OperationResult.Fail(OperationErrorCode.NotSupported, "não usado neste teste."));
    }
}
