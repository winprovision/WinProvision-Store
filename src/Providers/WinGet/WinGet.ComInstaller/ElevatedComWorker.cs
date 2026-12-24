using WinProvision.Contracts.Operations;

namespace WinProvision.Providers.WinGet.ComInstaller;

/// <summary>Lado elevado: valida o pedido, executa no próprio processo e escreve uma mensagem por linha.</summary>
public static class ElevatedComWorker
{
    /// <param name="arguments">Pedido codificado e identificador do evento de cancelamento.</param>
    /// <returns>0 quando o resultado foi escrito, mesmo que a operação tenha falhado.</returns>
    public static async Task<int> RunAsync(IReadOnlyList<string> arguments, IWinGetComEngine engine, bool isElevated,
        TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(output);

        if (!isElevated || arguments.Count != 2 || !Guid.TryParseExact(arguments[1], "N", out var id)
            || ElevatedComProtocol.Decode(arguments[0]) is not { } request)
            return 2;

        var sync = new object();
        void Write(string line)
        {
            lock (sync)
            {
                output.WriteLine(line);
                output.Flush();
            }
        }

        using var cancellation = new CancellationTokenSource();
        using var cancelEvent = new EventWaitHandle(false, EventResetMode.ManualReset, ElevatedComProtocol.CancelEventPrefix + id.ToString("N"));
        var registration = ThreadPool.RegisterWaitForSingleObject(cancelEvent, (_, _) => cancellation.Cancel(),
            null, Timeout.Infinite, executeOnlyOnce: true);
        try
        {
            Write(ElevatedComProtocol.ReadyMarker);
            var outcome = await engine.ExecuteAsync(request,
                new Relay(value => Write(ElevatedComProtocol.Format(new ComWorkerMessage(Progress: value)))),
                cancellation.Token).ConfigureAwait(false);
            Write(ElevatedComProtocol.Format(new ComWorkerMessage(Result: outcome.Result, InstallerStarted: outcome.InstallerStarted)));
            return 0;
        }
        finally
        {
            registration.Unregister(null);
        }
    }

    private sealed class Relay(Action<OperationProgress> handler) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => handler(value);
    }
}
