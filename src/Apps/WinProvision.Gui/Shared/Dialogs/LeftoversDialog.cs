// Lista de sobras depois de desinstalar (BLOCO-393). Nada é apagado sem marcação e confirmação.
using Avalonia.Controls;
using Avalonia.Media;
using WinProvision.Platform.Leftovers;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Shared.Dialogs;

public static class LeftoversDialog
{
    /// <summary>Itens marcados para remover; vazio quando o usuário fecha ou mantém tudo.</summary>
    public static async Task<IReadOnlyList<Leftover>> ShowAsync(Control anchor, string packageName, IReadOnlyList<Leftover> items) =>
        await ModalDialog.ShowAsync<IReadOnlyList<Leftover>>(anchor, Localizer.T("Leftovers"), close =>
        {
            var boxes = items.Select(item => new CheckBox
            {
                // Sugestões começam desmarcadas.
                IsChecked = item.Certain,
                Tag = item,
                Content = new TextBlock { Text = $"{item.Target}\n{Localizer.T(item.Reason)}", TextWrapping = TextWrapping.Wrap },
            }).ToList();

            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(new TextBlock
            {
                Text = string.Format(Localizer.T("{0} left these items behind. Select what to remove."), packageName),
                TextWrapping = TextWrapping.Wrap,
            });
            body.Children.AddRange(boxes);

            var keep = ModalDialog.Button(Localizer.T("Keep everything"), () => close([]));
            ModalDialog.FocusWhenShown(keep);
            var remove = ModalDialog.Button(Localizer.T("Remove selected"),
                () => close(boxes.Where(box => box.IsChecked == true).Select(box => (Leftover)box.Tag!).ToList()), accent: true);
            return ModalDialog.Options(body, keep, remove);
        }) ?? [];
}
