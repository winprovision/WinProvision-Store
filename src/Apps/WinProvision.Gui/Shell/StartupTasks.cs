namespace WinProvision.Gui.Shell;

/// <summary>
/// O que roda quando o app abre. O <c>Window.Opened</c> do Avalonia dispara de novo toda vez que a janela volta da
/// bandeja; por isso só a primeira abertura executa as tarefas.
/// </summary>
public sealed class StartupTasks
{
    private readonly List<Action> _tasks = [];
    private bool _started;

    public void Add(Action task)
    {
        ArgumentNullException.ThrowIfNull(task);
        _tasks.Add(task);
    }

    /// <summary>Executa as tarefas na ordem em que foram adicionadas; as chamadas seguintes não fazem nada.</summary>
    public void RunOnce()
    {
        if (_started)
            return;

        _started = true;
        foreach (var task in _tasks)
            task();
        _tasks.Clear();
    }
}
