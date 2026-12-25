// Lista de sobras depois de desinstalar (BLOCO-393). Nada é apagado sem marcação e confirmação.
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using WinProvision.Platform.Leftovers;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Shared.Dialogs;

public static class LeftoversDialog
{
    /// <summary>Itens marcados para remover; vazio quando o usuário mantém tudo e nulo quando fecha sem decidir.</summary>
    public static Task<IReadOnlyList<Leftover>?> ShowAsync(Control anchor, string packageName, IReadOnlyList<Leftover> items) =>
        ModalDialog.ShowAsync<IReadOnlyList<Leftover>>(anchor, Localizer.T("Leftovers"), close =>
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
            body.Children.Add(new TextBlock
            {
                Text = Localizer.T("Close this window to decide the next time the app opens."),
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.7,
            });

            var keep = ModalDialog.Button(Localizer.T("Keep everything"), () => close([]));
            ModalDialog.FocusWhenShown(keep);
            var remove = ModalDialog.Button(Localizer.T("Remove selected"),
                () => close(boxes.Where(box => box.IsChecked == true).Select(box => (Leftover)box.Tag!).ToList()), accent: true);

            // Um desinstalador mais lento que a espera ainda pode apagar itens com a lista aberta.
            var watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            watch.Tick += (_, _) => HideGone(boxes, () => close([]));
            body.AttachedToVisualTree += (_, _) => watch.Start();
            body.DetachedFromVisualTree += (_, _) => watch.Stop();
            return ModalDialog.Options(body, keep, remove);
        });

    /// <summary>Tira da lista o que já não existe; sem nada para decidir, a janela fecha.</summary>
    private static void HideGone(IReadOnlyList<CheckBox> boxes, Action closeEmpty)
    {
        foreach (var box in boxes.Where(box => box.IsVisible && ((Leftover)box.Tag!).IsGone))
        {
            box.IsChecked = false;
            box.IsVisible = false;
        }

        if (boxes.All(box => !box.IsVisible))
            closeEmpty();
    }
}
