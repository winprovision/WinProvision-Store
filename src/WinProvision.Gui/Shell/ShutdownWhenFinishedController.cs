namespace WinProvision.Gui.Shell;

public enum PostQueuePowerAction
{
    None,
    Shutdown,
    Restart,
}

/// <summary>
/// Controla o estado armado para desligar ou reiniciar o computador após o término da fila de operações.
/// Custo em idle igual a zero: não usa timers nem polling.
/// </summary>
public sealed class ShutdownWhenFinishedController
{
    private bool _sawActiveWorkWhileArmed;

    public PostQueuePowerAction ArmedAction { get; private set; }

    public bool IsArmed => ArmedAction != PostQueuePowerAction.None;

    public event Action? StateChanged;

    public event Action<PostQueuePowerAction>? TriggerRequested;

    public event Action? CountdownCancelled;

    public void Arm(PostQueuePowerAction action, bool hasActiveOperations)
    {
        if (action == PostQueuePowerAction.None)
        {
            Disarm();
            return;
        }

        ArmedAction = action;
        _sawActiveWorkWhileArmed = hasActiveOperations;
        StateChanged?.Invoke();
    }

    public void Toggle(PostQueuePowerAction action, bool hasActiveOperations)
    {
        if (ArmedAction == action)
            Disarm();
        else
            Arm(action, hasActiveOperations);
    }

    public void Disarm()
    {
        ArmedAction = PostQueuePowerAction.None;
        _sawActiveWorkWhileArmed = false;
        StateChanged?.Invoke();
        CountdownCancelled?.Invoke();
    }

    public void OnQueueChanged(int activeOperationsCount)
    {
        if (activeOperationsCount > 0)
        {
            if (IsArmed)
                _sawActiveWorkWhileArmed = true;

            // Cancela qualquer contagem regressiva já aberta quando uma nova operação começa.
            CountdownCancelled?.Invoke();
            return;
        }

        if (!IsArmed || !_sawActiveWorkWhileArmed)
            return;

        var action = ArmedAction;
        ArmedAction = PostQueuePowerAction.None;
        _sawActiveWorkWhileArmed = false;
        StateChanged?.Invoke();
        TriggerRequested?.Invoke(action);
    }
}
