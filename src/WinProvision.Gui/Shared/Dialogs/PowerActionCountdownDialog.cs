using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using WinProvision.Gui.Shell;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Shared.Dialogs;

/// <summary>
/// Diálogo modal com contagem regressiva para confirmar desligamento ou reinício após a fila concluir.
/// O <see cref="DispatcherTimer"/> só existe enquanto o diálogo estiver aberto.
/// </summary>
public static class PowerActionCountdownDialog
{
    public static async Task<bool> ShowAsync(
        Control anchor,
        PostQueuePowerAction action,
        CancellationToken cancellationToken = default,
        int seconds = 30)
    {
        if (action == PostQueuePowerAction.None || cancellationToken.IsCancellationRequested)
            return false;

        var title = action == PostQueuePowerAction.Shutdown
            ? Localizer.T("Shutdown the computer?")
            : Localizer.T("Restart the computer?");
        var confirmLabel = action == PostQueuePowerAction.Shutdown
            ? Localizer.T("Shutdown now")
            : Localizer.T("Restart now");
        var messageTemplate = action == PostQueuePowerAction.Shutdown
            ? Localizer.T("All queued operations finished. The computer will shut down in {0} seconds.")
            : Localizer.T("All queued operations finished. The computer will restart in {0} seconds.");

        var remaining = Math.Max(0, seconds);
        if (remaining == 0)
            return true;

        DispatcherTimer? timer = null;
        CancellationTokenRegistration registration = default;
        var closed = false;

        void StopAndDispose()
        {
            timer?.Stop();
            registration.Dispose();
        }

        try
        {
            return await ModalDialog.ShowAsync<bool>(anchor, title, close =>
            {
                void Finish(bool confirm)
                {
                    if (closed)
                        return;

                    closed = true;
                    StopAndDispose();
                    close(confirm);
                }

                var body = new TextBlock
                {
                    Text = string.Format(messageTemplate, remaining),
                    TextWrapping = TextWrapping.Wrap,
                };

                timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                timer.Tick += (_, _) =>
                {
                    if (closed)
                    {
                        timer.Stop();
                        return;
                    }

                    remaining--;
                    if (remaining <= 0)
                    {
                        Finish(true);
                        return;
                    }

                    body.Text = string.Format(messageTemplate, remaining);
                };

                body.DetachedFromVisualTree += (_, _) => StopAndDispose();
                registration = cancellationToken.Register(() => Dispatcher.UIThread.Post(() => Finish(false)));
                timer.Start();

                var dismiss = ModalDialog.Button(Localizer.T("Cancel"), () => Finish(false));
                ModalDialog.FocusWhenShown(dismiss);
                var primary = ModalDialog.Button(confirmLabel, () => Finish(true), accent: true);
                return ModalDialog.Confirmation(body, primary, dismiss);
            }, ModalDialog.ConfirmationWidth);
        }
        finally
        {
            closed = true;
            StopAndDispose();
        }
    }
}
