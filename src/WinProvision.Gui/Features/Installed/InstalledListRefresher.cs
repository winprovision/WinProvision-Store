// Mantém a página Instalados em dia com o que outras páginas instalam, atualizam ou removem.
using WinProvision.Orchestration;

namespace WinProvision.Gui.Features.Installed;

/// <summary>
/// Pede uma única recarga quando termina a última operação em andamento. <paramref name="reload"/> pode ser chamado de
/// qualquer thread. Quando <paramref name="pageReloadsItself"/>, a página já vai recarregar por conta própria.
/// </summary>
public sealed class InstalledListRefresher(Action reload, Func<bool> pageReloadsItself)
{
    private readonly Lock _gate = new();
    private readonly HashSet<OperationRun> _active = [];
    private bool _changed;

    public void Track(OperationRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (run.Action is not ("install" or "upgrade" or "uninstall"))
            return;

        lock (_gate)
            _active.Add(run);
        run.Changed += OnChanged;
    }

    private void OnChanged(OperationRun run)
    {
        if (!run.IsFinished)
            return;

        lock (_gate)
        {
            if (!_active.Remove(run))
                return;

            // Uma falha também pode ter mudado a lista: o programa saiu e a nova instalação não terminou.
            _changed |= run.State != OperationRunState.Canceled;
            if (_active.Count > 0 || !_changed)
                return;
            _changed = false;
        }

        if (!pageReloadsItself())
            reload();
    }
}
