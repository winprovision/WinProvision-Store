using Avalonia.Controls;
using Avalonia.Media;
using WinProvision.Gui.Shared.Dialogs;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Shell;

/// <summary>Pergunta do <see cref="QuitGuard"/>; fechar o diálogo mantém o aplicativo aberto.</summary>
internal static class QuitDialog
{
    public static Task<QuitChoice> ShowAsync(Control anchor) =>
        ModalDialog.ShowAsync<QuitChoice>(anchor, Localizer.T("Operations are in progress"), close =>
        {
            var body = new TextBlock
            {
                Text = Localizer.T("Exiting now drops the operations still in the queue. An installer that already started may keep running on its own, without tracking."),
                TextWrapping = TextWrapping.Wrap,
            };
            var finish = ModalDialog.Button(Localizer.T("Finish, then exit"), () => close(QuitChoice.ExitWhenDone), accent: true);
            ModalDialog.FocusWhenShown(finish);
            return ModalDialog.Confirmation(body, finish, ModalDialog.Button(Localizer.T("Exit now"), () => close(QuitChoice.ExitNow)));
        }, ModalDialog.ConfirmationWidth);
}
