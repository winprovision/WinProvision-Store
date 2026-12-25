namespace WinProvision.Core.Concurrency;

/// <summary>
/// Junta consultas iguais que começam quase juntas (Instalados e Atualizações, na abertura) em uma só execução.
/// Não é cache: o resultado não é guardado, e quem chega depois da janela, ou depois de <see cref="Forget"/>,
/// executa a própria consulta.
/// </summary>
public sealed class RunningQuery<T>(TimeSpan? joinWindow = null)
{
    private sealed class Execution(CancellationTokenSource stop, long startedAt)
    {
        public CancellationTokenSource Stop { get; } = stop;
        public long StartedAt { get; } = startedAt;
        public Task<T> Task { get; set; } = null!;
        public int Waiters { get; set; }
    }

    private readonly long _windowMs = (long)(joinWindow ?? TimeSpan.FromSeconds(1)).TotalMilliseconds;
    private readonly Lock _gate = new();
    private Execution? _current;

    /// <summary>Espera a consulta em andamento ou inicia outra. A execução só é cancelada quando todos desistem.</summary>
    public async Task<T> RunAsync(Func<CancellationToken, Task<T>> query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();

        Execution execution;
        lock (_gate)
        {
            if (_current is { Task.IsCompleted: false, Waiters: > 0 } running
                && Environment.TickCount64 - running.StartedAt < _windowMs)
            {
                execution = running;
            }
            else
            {
                execution = new Execution(new CancellationTokenSource(), Environment.TickCount64);
                var token = execution.Stop.Token;
                execution.Task = Task.Run(() => query(token), CancellationToken.None);
                _current = execution;
            }

            execution.Waiters++;
        }

        try
        {
            return await execution.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Leave(execution);
        }
    }

    /// <summary>O que está em andamento pode já não valer (algo foi instalado ou removido): a próxima consulta começa do zero.</summary>
    public void Forget()
    {
        lock (_gate)
            _current = null;
    }

    private void Leave(Execution execution)
    {
        lock (_gate)
        {
            if (--execution.Waiters > 0)
                return;

            if (ReferenceEquals(_current, execution))
                _current = null;
        }

        if (!execution.Task.IsCompleted)
        {
            execution.Stop.Cancel();
            // Ninguém mais espera: a falha do cancelamento é observada aqui.
            _ = execution.Task.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }
}
