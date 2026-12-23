using WinProvision.Gui.Shell;
using Xunit;

namespace WinProvision.Gui.Tests;

/// <summary>BLOCO-379: controle de desligar/reiniciar ao concluir a fila de operações.</summary>
public sealed class ShutdownWhenFinishedTests
{
    [Fact]
    public void ArmToggleAndDisarmUpdateStateAndNotify()
    {
        var controller = new ShutdownWhenFinishedController();
        var stateChanges = 0;
        var cancelled = 0;
        controller.StateChanged += () => stateChanges++;
        controller.CountdownCancelled += () => cancelled++;

        Assert.False(controller.IsArmed);
        Assert.Equal(PostQueuePowerAction.None, controller.ArmedAction);

        controller.Arm(PostQueuePowerAction.Shutdown, hasActiveOperations: true);
        Assert.True(controller.IsArmed);
        Assert.Equal(PostQueuePowerAction.Shutdown, controller.ArmedAction);
        Assert.Equal(1, stateChanges);
        Assert.Equal(0, cancelled);

        controller.Toggle(PostQueuePowerAction.Restart, hasActiveOperations: true);
        Assert.Equal(PostQueuePowerAction.Restart, controller.ArmedAction);
        Assert.Equal(2, stateChanges);
        Assert.Equal(0, cancelled);

        controller.Toggle(PostQueuePowerAction.Restart, hasActiveOperations: true);
        Assert.False(controller.IsArmed);
        Assert.Equal(PostQueuePowerAction.None, controller.ArmedAction);
        Assert.Equal(3, stateChanges);
        Assert.Equal(1, cancelled);

        controller.Arm(PostQueuePowerAction.Shutdown, hasActiveOperations: false);
        Assert.True(controller.IsArmed);
        controller.Arm(PostQueuePowerAction.None, hasActiveOperations: true);
        Assert.False(controller.IsArmed);
        Assert.Equal(5, stateChanges);
        Assert.Equal(2, cancelled);

        controller.Disarm();
        Assert.False(controller.IsArmed);
        Assert.Equal(6, stateChanges);
        Assert.Equal(3, cancelled);
    }

    [Fact]
    public void ArmedWithEmptyQueueDoesNotTriggerOnZero()
    {
        var controller = new ShutdownWhenFinishedController();
        var triggers = new List<PostQueuePowerAction>();
        controller.TriggerRequested += triggers.Add;

        controller.Arm(PostQueuePowerAction.Shutdown, hasActiveOperations: false);
        controller.OnQueueChanged(0);

        Assert.Empty(triggers);
        Assert.True(controller.IsArmed);
        Assert.Equal(PostQueuePowerAction.Shutdown, controller.ArmedAction);
    }

    [Fact]
    public void ArmedWithActiveWorkTriggersOnceAndDisarmsWhenQueueFinishes()
    {
        var controller = new ShutdownWhenFinishedController();
        var triggers = new List<PostQueuePowerAction>();
        var stateChanges = 0;
        controller.TriggerRequested += triggers.Add;
        controller.StateChanged += () => stateChanges++;

        controller.Arm(PostQueuePowerAction.Restart, hasActiveOperations: true);
        controller.OnQueueChanged(0);
        controller.OnQueueChanged(0);

        Assert.Equal([PostQueuePowerAction.Restart], triggers);
        Assert.False(controller.IsArmed);
        Assert.Equal(PostQueuePowerAction.None, controller.ArmedAction);
        Assert.Equal(2, stateChanges);
    }

    [Fact]
    public void ArmedWithEmptyQueueTriggersOnceAfterWorkStartsAndFinishes()
    {
        var controller = new ShutdownWhenFinishedController();
        var triggers = new List<PostQueuePowerAction>();
        controller.TriggerRequested += triggers.Add;

        controller.Arm(PostQueuePowerAction.Shutdown, hasActiveOperations: false);
        controller.OnQueueChanged(0);
        Assert.Empty(triggers);

        controller.OnQueueChanged(1);
        Assert.Empty(triggers);

        controller.OnQueueChanged(0);
        controller.OnQueueChanged(0);
        Assert.Equal([PostQueuePowerAction.Shutdown], triggers);
        Assert.False(controller.IsArmed);
    }

    [Fact]
    public void NewActiveOperationCancelsCountdownEvenWhenDisarmed()
    {
        var controller = new ShutdownWhenFinishedController();
        var triggers = new List<PostQueuePowerAction>();
        var cancelled = 0;
        controller.TriggerRequested += triggers.Add;
        controller.CountdownCancelled += () => cancelled++;

        controller.Arm(PostQueuePowerAction.Shutdown, hasActiveOperations: true);
        controller.OnQueueChanged(0);
        Assert.Equal([PostQueuePowerAction.Shutdown], triggers);
        Assert.False(controller.IsArmed);

        controller.OnQueueChanged(1);
        Assert.Equal(1, cancelled);

        controller.OnQueueChanged(0);
        Assert.Single(triggers);
    }
}
