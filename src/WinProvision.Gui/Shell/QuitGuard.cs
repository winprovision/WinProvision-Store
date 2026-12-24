// Sair com operações pendentes (BLOCO-454): fechar o processo descarta a fila, então o usuário escolhe antes.
using Avalonia.Controls;

namespace WinProvision.Gui.Shell;

/// <summary>O que o usuário quer quando pede para sair com operações pendentes. Dispensar o diálogo é <see cref="Stay"/>.</summary>
public enum QuitChoice
{
    Stay,
    ExitWhenDone,
    ExitNow,
}

/// <summary>Segura o fechamento que encerraria o aplicativo enquanto houver operações na fila ou em andamento.</summary>
public sealed class QuitGuard(
    Func<bool> isBusy,
    Func<Task<QuitChoice>> ask,
    Func<bool> isWindowVisible,
    Action hideWindow,
    Action quit,
    Action<bool> waitingChanged,
    Action stayed,
    Func<Task>? wait = null)
{
    private bool _confirmed;
    private bool _asking;
    private bool _waiting;

    /// <summary>
    /// Verdadeiro quando o fechamento precisa ser cancelado; nesse caso <see cref="ConfirmAsync"/> decide o que vem depois.
    /// Só os fechamentos pedidos pelo usuário perguntam: desligar o Windows ou atualizar o app não podem parar num diálogo.
    /// </summary>
    public bool ShouldHold(WindowCloseReason reason) =>
        !_confirmed && reason == WindowCloseReason.WindowClosing && isBusy();

    public async Task ConfirmAsync()
    {
        // Um segundo X com o diálogo aberto não abre outro.
        if (_asking)
            return;

        _asking = true;
        QuitChoice choice;
        try
        {
            choice = await ask();
        }
        finally
        {
            _asking = false;
        }

        if (choice == QuitChoice.ExitNow)
        {
            Exit();
            return;
        }

        stayed();
        if (choice == QuitChoice.ExitWhenDone)
            await ExitWhenDoneAsync();
    }

    private async Task ExitWhenDoneAsync()
    {
        hideWindow();
        if (_waiting)
            return;

        _waiting = true;
        waitingChanged(true);
        try
        {
            while (isBusy())
            {
                await (wait?.Invoke() ?? Task.Delay(TimeSpan.FromSeconds(1)));
                // Quem reabriu a janela desistiu de sair.
                if (isWindowVisible())
                    return;
            }
        }
        finally
        {
            _waiting = false;
            waitingChanged(false);
        }

        Exit();
    }

    private void Exit()
    {
        _confirmed = true;
        try
        {
            quit();
        }
        finally
        {
            // Outra confirmação (coleção não salva) pode manter o app aberto: o próximo fechamento volta a perguntar.
            _confirmed = false;
        }
    }
}
