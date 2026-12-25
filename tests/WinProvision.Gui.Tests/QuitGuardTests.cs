using Avalonia.Controls;
using WinProvision.Gui.Shell;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class QuitGuardTests
{
    private bool _busy = true;
    private bool _visible = true;
    private int _quits;
    private int _stays;
    private readonly List<bool> _waiting = [];

    private QuitGuard Guard(QuitChoice choice, Func<Task>? wait = null) => new(
        () => _busy,
        () => Task.FromResult(choice),
        () => _visible,
        () => _visible = false,
        () => _quits++,
        _waiting.Add,
        () => _stays++,
        wait);

    [Theory]
    [InlineData(WindowCloseReason.WindowClosing, true, true)]
    [InlineData(WindowCloseReason.WindowClosing, false, false)]
    [InlineData(WindowCloseReason.OSShutdown, true, false)]
    [InlineData(WindowCloseReason.ApplicationShutdown, true, false)]
    public void Holds_only_a_user_close_with_pending_operations(WindowCloseReason reason, bool busy, bool expected)
    {
        _busy = busy;
        Assert.Equal(expected, Guard(QuitChoice.Stay).ShouldHold(reason));
    }

    [Fact]
    public async Task Staying_does_not_quit()
    {
        await Guard(QuitChoice.Stay).ConfirmAsync();

        Assert.Equal((0, 1, true), (_quits, _stays, _visible));
    }

    [Fact]
    public async Task Exit_now_lets_the_close_through_once()
    {
        QuitGuard? guard = null;
        var held = true;
        guard = new QuitGuard(() => true, () => Task.FromResult(QuitChoice.ExitNow), () => true, () => { },
            () => held = guard!.ShouldHold(WindowCloseReason.WindowClosing), _ => { }, () => { });

        await guard.ConfirmAsync();

        Assert.False(held);
        Assert.True(guard.ShouldHold(WindowCloseReason.WindowClosing));
    }

    [Fact]
    public async Task Exit_when_done_hides_and_quits_after_the_queue()
    {
        await Guard(QuitChoice.ExitWhenDone, () => { _busy = false; return Task.CompletedTask; }).ConfirmAsync();

        Assert.Equal((1, false), (_quits, _visible));
        Assert.Equal([true, false], _waiting);
    }

    [Fact]
    public async Task Reopening_the_window_gives_up_the_exit()
    {
        await Guard(QuitChoice.ExitWhenDone, () => { _visible = true; return Task.CompletedTask; }).ConfirmAsync();

        Assert.Equal(0, _quits);
        Assert.Equal([true, false], _waiting);
    }
}
