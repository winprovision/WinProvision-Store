using WinProvision.Gui.Shell;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class StartupTasksTests
{
    [Fact]
    public void ReturningFromTheTrayDoesNotRepeatTheStartupTasks()
    {
        var ran = new List<string>();
        var startup = new StartupTasks();
        startup.Add(() => ran.Add("listas"));
        startup.Add(() => ran.Add("backup"));

        startup.RunOnce();
        startup.RunOnce();

        Assert.Equal(["listas", "backup"], ran);
    }
}
