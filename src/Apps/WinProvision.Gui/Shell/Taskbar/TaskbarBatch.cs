using WinProvision.Core.WindowsApi;

namespace WinProvision.Gui.Shell.Taskbar;

/// <summary>Uma operação do painel, no que interessa à barra de tarefas.</summary>
public readonly record struct TaskbarOperation(object Key, bool Running, bool Finished, bool Failed, double? Percentage);

public readonly record struct TaskbarStatus(TaskbarProgressState State, int Percentage);

/// <summary>
/// Progresso total da leva de operações. A leva guarda o que já passou por ela, para o total não voltar
/// atrás quando um cartão concluído sai do painel.
/// </summary>
public sealed class TaskbarBatch
{
    private readonly Dictionary<object, double> _done = [];

    public TaskbarStatus Update(IReadOnlyList<TaskbarOperation> operations)
    {
        var failed = operations.Any(operation => operation.Failed);
        if (operations.All(operation => operation.Finished))
        {
            _done.Clear();
            return failed
                ? new(TaskbarProgressState.Error, 100)
                : new(TaskbarProgressState.None, 0);
        }

        // Quem saiu do painel sem estar na leva atual foi cancelado ou concluído: conta como feito.
        var present = operations.Select(operation => operation.Key).ToHashSet();
        foreach (var key in _done.Keys.Where(key => !present.Contains(key)).ToList())
            _done[key] = 1;

        foreach (var operation in operations)
        {
            // Cartões já encerrados antes de a leva começar não entram na conta.
            if (operation.Finished && !_done.ContainsKey(operation.Key))
                continue;

            var fraction = operation.Finished ? 1 : Math.Clamp((operation.Percentage ?? 0) / 100, 0, 1);
            _done[operation.Key] = Math.Max(fraction, _done.GetValueOrDefault(operation.Key));
        }

        var percentage = (int)Math.Floor(_done.Values.Sum() / _done.Count * 100);
        var unknown = operations.Any(operation => operation.Running && operation.Percentage is null);
        if (failed)
            return new(TaskbarProgressState.Error, Math.Max(percentage, 1));

        // Sem número para mostrar (um só instalador calado, ou nada andou ainda): barra animada.
        return unknown && (_done.Count == 1 || percentage == 0)
            ? new(TaskbarProgressState.Indeterminate, 0)
            : new(TaskbarProgressState.Normal, percentage);
    }
}
