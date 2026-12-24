using WinProvision.Core.WindowsApi;
using WinProvision.Gui.Shell.Taskbar;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class TaskbarBatchTests
{
    [Fact]
    public void Total_counts_finished_and_partial_operations()
    {
        var batch = new TaskbarBatch();
        batch.Update([Running("a", 0), Queued("b"), Queued("c"), Queued("d")]);
        batch.Update([Done("a"), Running("b", 0), Queued("c"), Queued("d")]);

        var status = batch.Update([Done("a"), Done("b"), Running("c", 50), Queued("d")]);

        Assert.Equal(new TaskbarStatus(TaskbarProgressState.Normal, 62), status);
    }

    [Fact]
    public void Total_does_not_go_back_when_a_finished_card_leaves()
    {
        var batch = new TaskbarBatch();
        batch.Update([Running("a", 90), Queued("b")]);

        var status = batch.Update([Running("b", 0)]);

        Assert.Equal(50, status.Percentage);
    }

    [Fact]
    public void Single_silent_installer_is_indeterminate()
    {
        var batch = new TaskbarBatch();
        batch.Update([Running("a", 100)]);

        Assert.Equal(TaskbarProgressState.Indeterminate, batch.Update([Running("a", null)]).State);
    }

    [Fact]
    public void Failure_stays_red_and_success_clears()
    {
        var batch = new TaskbarBatch();

        Assert.Equal(TaskbarProgressState.Error, batch.Update([new("a", false, true, true, null)]).State);
        Assert.Equal(TaskbarProgressState.None, batch.Update([Done("a")]).State);
        Assert.Equal(TaskbarProgressState.None, batch.Update([]).State);
    }

    private static TaskbarOperation Running(string key, double? percentage) => new(key, true, false, false, percentage);

    private static TaskbarOperation Queued(string key) => new(key, false, false, false, null);

    private static TaskbarOperation Done(string key) => new(key, false, true, false, null);
}
