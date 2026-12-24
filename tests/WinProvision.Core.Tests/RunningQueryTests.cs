using WinProvision.Core.Concurrency;
using Xunit;

namespace WinProvision.Core.Tests;

public sealed class RunningQueryTests
{
    private static readonly TimeSpan Wide = TimeSpan.FromMinutes(5);

    [Fact]
    public async Task ConcurrentCallersShareOneExecution()
    {
        var query = new RunningQuery<int>(Wide);
        var release = new TaskCompletionSource();
        var runs = 0;
        async Task<int> Work(CancellationToken _) { var run = Interlocked.Increment(ref runs); await release.Task; return run; }

        var first = query.RunAsync(Work);
        var second = query.RunAsync(Work);
        release.SetResult();

        int[] results = await Task.WhenAll(first, second);
        Assert.All(results, run => Assert.Equal(1, run));
        // Não é cache: terminada a consulta, a próxima executa de novo.
        Assert.Equal(2, await query.RunAsync(Work));
    }

    [Fact]
    public async Task AfterForgetOrTheWindowTheQueryRunsAgain()
    {
        var release = new TaskCompletionSource();
        var runs = 0;
        async Task<int> Work(CancellationToken _) { var run = Interlocked.Increment(ref runs); await release.Task; return run; }

        var forgotten = new RunningQuery<int>(Wide);
        var first = forgotten.RunAsync(Work);
        forgotten.Forget();
        var second = forgotten.RunAsync(Work);
        var late = new RunningQuery<int>(TimeSpan.Zero);
        var third = late.RunAsync(Work);
        var fourth = late.RunAsync(Work);
        release.SetResult();

        await Task.WhenAll(first, second, third, fourth);
        Assert.Equal(4, runs);
    }

    [Fact]
    public async Task ExecutionIsCancelledOnlyWhenEveryoneGivesUp()
    {
        var query = new RunningQuery<int>(Wide);
        var stopped = new TaskCompletionSource();
        async Task<int> Work(CancellationToken token)
        {
            token.Register(stopped.SetResult);
            await Task.Delay(Timeout.Infinite, token);
            return 0;
        }

        using var one = new CancellationTokenSource();
        using var two = new CancellationTokenSource();
        var first = query.RunAsync(Work, one.Token);
        var second = query.RunAsync(Work, two.Token);

        await one.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.False(stopped.Task.IsCompleted);
        Assert.False(second.IsCompleted);

        await two.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
