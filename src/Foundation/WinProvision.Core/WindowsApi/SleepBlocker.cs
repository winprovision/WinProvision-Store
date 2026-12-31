using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Power;
using Windows.Win32.System.Threading;

namespace WinProvision.Core.WindowsApi;

/// <summary>
/// Pede ao Windows que não suspenda por inatividade enquanto o objeto existir (a tela pode apagar). Não vale contra o
/// botão de energia, a tampa ou o menu Iniciar, e com Modern Standby na bateria o Windows encerra o pedido 5 minutos
/// depois do tempo de suspensão. O Windows solta o pedido se o processo morrer. Um pedido de energia, ao contrário de
/// <c>SetThreadExecutionState</c>, não é preso a uma thread.
/// </summary>
/// <remarks>https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-powercreaterequest</remarks>
public static class SleepBlocker
{
    /// <returns>Nulo se o Windows recusar o pedido: a execução segue sem o bloqueio.</returns>
    public static unsafe IDisposable? TryStart(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        fixed (char* text = reason)
        {
            var context = new REASON_CONTEXT
            {
                Version = 0,
                Flags = POWER_REQUEST_CONTEXT_FLAGS.POWER_REQUEST_CONTEXT_SIMPLE_STRING,
            };
            context.Reason.SimpleReasonString = new PWSTR(text);

            // O Windows copia o texto: o ponteiro só precisa valer durante a chamada.
            var request = PInvoke.PowerCreateRequest(in context);
            if (!request.IsInvalid && PInvoke.PowerSetRequest(request, POWER_REQUEST_TYPE.PowerRequestSystemRequired))
            {
                // Com Modern Standby, impede também que o processo seja suspenso. Se o Windows recusar, o outro vale.
                _ = PInvoke.PowerSetRequest(request, POWER_REQUEST_TYPE.PowerRequestExecutionRequired);
                return request;
            }

            request.Dispose();
            return null;
        }
    }
}
