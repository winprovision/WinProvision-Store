using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using Xunit;

namespace WinProvision.Core.Tests;

public sealed class ProcessRunnerTests
{
    [Fact]
    public async Task RunAsyncCapturesStandardOutputAndExitCode()
    {
        var runner = new ProcessRunner();
        var result = await runner.RunAsync(new ProcessRunOptions(
            "cmd.exe",
            ["/c", "echo hello-winprovision"]));

        Assert.Equal(0, result.ExitCode);
        Assert.False(result.TimedOut);
        Assert.Contains("hello-winprovision", result.StandardOutput, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunAsyncWhenTimeoutExpiresMarksTimedOut()
    {
        var runner = new ProcessRunner();
        var result = await runner.RunAsync(new ProcessRunOptions(
            "powershell.exe",
            ["-NoProfile", "-Command", "Start-Sleep -Seconds 5"],
            Timeout: TimeSpan.FromMilliseconds(250)));

        Assert.True(result.TimedOut);
    }

    [Theory]
    [InlineData("cmd.exe", false)]
    [InlineData(ElevatorCommandLine.ExecutableName, true)] // o programa elevado fica fora do alcance do encerramento
    public async Task CancellingTellsWhetherTheEndIsProven(string name, bool mayBeRunning)
    {
        var folder = Directory.CreateTempSubdirectory("wp-runner");
        try
        {
            var file = Path.Combine(folder.FullName, name);
            File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), file);
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ProcessRunner().RunAsync(
                new ProcessRunOptions(file, ["/c", "ping -n 30 127.0.0.1"]), cancellation.Token));

            Assert.Equal(mayBeRunning, error is ProcessStillRunningException);
        }
        finally
        {
            await DeleteAsync(folder);
        }
    }

    [Fact]
    public async Task ACancelledTokenStartsNothing() =>
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ProcessRunner().RunAsync(
            new ProcessRunOptions("nao-existe.exe", []), new CancellationToken(canceled: true)));

    // O Windows libera o executável um instante depois de o processo ser encerrado.
    private static async Task DeleteAsync(DirectoryInfo folder)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                folder.Delete(recursive: true);
                return;
            }
            catch (Exception ex) when (attempt < 20 && ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(100);
            }
        }
    }
}

public sealed class ContractsAndEnvironmentTests
{
    [Fact]
    public void OperationResultOkAndFailSetExpectedFlags()
    {
        var ok = OperationResult.Ok("done");
        var reboot = OperationResult.RebootRequired("restart");
        var fail = OperationResult.Fail(OperationErrorCode.PackageNotFound, "missing", 404);

        Assert.True(ok.IsSuccess);
        Assert.True(reboot.IsSuccess);
        Assert.False(fail.IsSuccess);
        Assert.Equal(OperationErrorCode.PackageNotFound, fail.ErrorCode);
        Assert.Equal(404, fail.NativeExitCode);
    }

    [Fact]
    public void ExecutionEnvironmentReturnsArchitectureAndPhase()
    {
        var env = new ExecutionEnvironment();
        var info = env.GetCurrent();

        Assert.False(string.IsNullOrWhiteSpace(info.Architecture));
    }
}
