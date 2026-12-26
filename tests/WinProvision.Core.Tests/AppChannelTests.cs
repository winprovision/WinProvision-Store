using WinProvision.Core.Ipc;
using Xunit;

namespace WinProvision.Core.Tests;

// O canal depende do pool de threads e o cliente só espera 400 ms pela conexão. Com o pool ocupado por outros testes em
// paralelo, o pedido volta nulo sem haver defeito no canal.
[CollectionDefinition("AppChannel", DisableParallelization = true)]
public sealed class AppChannelCollectionDefinition;

[Collection("AppChannel")]
public sealed class AppChannelTests
{
    private readonly string _pipe = $"wp-test-{Guid.NewGuid():N}";

    [Fact]
    public async Task RequestsAreAnsweredOneAfterAnother()
    {
        using var stop = new CancellationTokenSource();
        var received = new List<string>();
        var server = AppChannel.ServeAsync((command, argument) =>
        {
            received.Add($"{command}|{argument}");
            return Task.FromResult(new AppReply(true, Version: "2.0.0", Updates: [new AppUpdate("winget", "a", "Ação", "1", "2")]));
        }, _pipe, stop.Token);

        var first = await AppChannel.SendAsync(AppChannel.Status, "", _pipe, default);
        var second = await AppChannel.SendAsync(AppChannel.Open, "winprovision://package?id=a b", _pipe, default);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal("Ação", Assert.Single(first.Updates!).Name);
        Assert.True(second.Ok);
        Assert.Equal(["status|", "open|winprovision://package?id=a b"], received);
        await stop.CancelAsync();
        await server.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task OversizedRequestIsDroppedAndTheChannelKeepsWorking()
    {
        using var stop = new CancellationTokenSource();
        _ = AppChannel.ServeAsync((_, _) => Task.FromResult(new AppReply(true)), _pipe, stop.Token);

        Assert.Null(await AppChannel.SendAsync("x", new string('a', AppChannel.MaxRequestBytes * 3), _pipe, default));
        Assert.True((await AppChannel.SendAsync("x", "", _pipe, default))!.Ok);
        await stop.CancelAsync();
    }

    [Fact]
    public async Task WithoutTheAppThereIsNoReply() => Assert.Null(await AppChannel.SendAsync("status", "", _pipe, default));
}
