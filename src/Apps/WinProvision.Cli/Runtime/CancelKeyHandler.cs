using WinProvision.Cli.Output;

namespace WinProvision.Cli.Runtime;

/// <summary>
/// Ctrl+C: o primeiro pede cancelamento; o segundo encerra na hora com <see cref="ExitCodes.Cancelled"/>,
/// para não ficar preso a um processo filho que ignora o cancelamento.
/// </summary>
public sealed class CancelKeyHandler(
    CancellationTokenSource cancellation,
    TextWriter stderr,
    Action<int> exit,
    Action? cleanup = null)
{
    private int presses;

    public void Press()
    {
        if (Interlocked.Increment(ref presses) > 1)
        {
            cleanup?.Invoke();
            exit(ExitCodes.Cancelled);
            return;
        }

        cleanup?.Invoke();
        stderr.WriteLine("Cancelando… pressione Ctrl+C de novo para forçar a saída.");
        cancellation.Cancel();
    }
}
