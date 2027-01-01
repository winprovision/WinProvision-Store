using System.Diagnostics;
using Process = System.Diagnostics.Process;

namespace WinProvision.Gui.Features.Setup;

/// <summary>O que a tela combina com os outros processos: o script do primeiro logon, a CLI e as outras telas.</summary>
public static class SetupScreenSystem
{
    /// <summary>
    /// Volta quando o mutex do script e o arquivo de pendência deixam de existir (ou nunca existiram, como na retomada) ou no
    /// tempo máximo.
    /// </summary>
    public static async Task WaitForScriptAsync(string mutexName, string pendingFile, TimeSpan timeout)
    {
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (Environment.TickCount64 < deadline)
        {
            try
            {
                if (Mutex.TryOpenExisting(mutexName, out var running))
                    running.Dispose();
                else if (!File.Exists(pendingFile))
                    return;
            }
            catch (UnauthorizedAccessException)
            {
                // Existe, mas é de outro nível de permissão: continua esperando.
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500));
        }
    }

    /// <summary>
    /// Cancela pouco depois de o processo sair, mesmo que ele já tenha saído; o processo é descartado aqui.
    /// </summary>
    public static CancellationToken CancelAfterExit(Process process, TimeSpan delay)
    {
        ArgumentNullException.ThrowIfNull(process);
        var exited = new CancellationTokenSource();
        process.Exited += (_, _) =>
        {
            exited.CancelAfter(delay);
            process.Dispose();
        };
        // Só depois de assinar: uma saída imediata dispara o evento ao ser ligado.
        process.EnableRaisingEvents = true;
        return exited.Token;
    }

    /// <summary>
    /// Pede às telas dos outros processos que fechem e passa a ouvir o mesmo pedido. Cada tela tem o próprio sinal, para
    /// a nova nunca consumir o que mandou.
    /// </summary>
    public static IDisposable ReplaceOlderScreens(string prefix, int processId, IEnumerable<int> others, Action replaced)
    {
        ArgumentNullException.ThrowIfNull(others);
        ArgumentNullException.ThrowIfNull(replaced);
        var own = new EventWaitHandle(false, EventResetMode.AutoReset, $"{prefix}.{processId}");
        var wait = ThreadPool.RegisterWaitForSingleObject(own, (_, _) => replaced(), null, Timeout.Infinite, executeOnlyOnce: true);
        foreach (var other in others.Where(id => id != processId))
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting($"{prefix}.{other}", out var older))
                {
                    using (older)
                        older.Set();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Sem o sinal ficam duas telas; nada deixa de funcionar.
            }
        }

        return new Listening(own, wait);
    }

    private sealed class Listening(EventWaitHandle signal, RegisteredWaitHandle wait) : IDisposable
    {
        public void Dispose()
        {
            wait.Unregister(null);
            signal.Dispose();
        }
    }
}
