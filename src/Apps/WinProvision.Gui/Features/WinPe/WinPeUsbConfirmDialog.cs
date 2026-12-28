using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WinProvision.Gui.Shared.Dialogs;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.WinPe;

/// <summary>
/// Diálogo de confirmação destrutiva para criação do pendrive WinPE: exibe todos os dados do disco
/// (modelo, série, tamanho, volumes e arquivos na raiz) e exige digitar exatamente <c>APAGAR</c>.
/// </summary>
public static class WinPeUsbConfirmDialog
{
    public const string RequiredKeyword = "APAGAR";

    public static Task<bool> ShowAsync(Control anchor, WinPeUsbCandidateItem disk)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(disk);

        return ModalDialog.ShowAsync<bool>(anchor, Localizer.T("Confirm erasing USB flash drive"), close =>
        {
            var warning = new TextBlock
            {
                Text = Localizer.T("ALL partitions and files on the selected USB drive will be permanently erased and replaced with a bootable WinPE drive (FAT32 + NTFS)."),
                TextWrapping = TextWrapping.Wrap,
                FontWeight = FontWeight.SemiBold,
            };

            var details = new StackPanel { Spacing = 4 };
            details.Children.Add(new TextBlock
            {
                Text = disk.Title,
                FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            });
            details.Children.Add(new TextBlock
            {
                Text = $"{Localizer.T("Model")}: {disk.ModelText}",
                TextWrapping = TextWrapping.Wrap,
            });
            details.Children.Add(new TextBlock
            {
                Text = $"{Localizer.T("Serial number")}: {disk.SerialText}",
                TextWrapping = TextWrapping.Wrap,
            });
            details.Children.Add(new TextBlock
            {
                Text = $"{Localizer.T("Size")}: {disk.SizeText}",
                TextWrapping = TextWrapping.Wrap,
            });
            details.Children.Add(new TextBlock
            {
                Text = Localizer.T("Volumes and root contents:"),
                FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(0, 6, 0, 0),
            });

            foreach (var volumeLine in disk.VolumeDetails)
            {
                details.Children.Add(new TextBlock
                {
                    Text = "• " + volumeLine,
                    FontFamily = new FontFamily("Cascadia Mono,Consolas"),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                });
            }

            var detailsBorder = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10),
                BorderThickness = new Thickness(1),
                Child = details,
            };
            detailsBorder.Bind(Border.BackgroundProperty, detailsBorder.GetResourceObservable("StatusErrorBackground"));
            detailsBorder.Bind(Border.BorderBrushProperty, detailsBorder.GetResourceObservable("StatusErrorBorderBrush"));

            var prompt = new TextBlock
            {
                Text = Localizer.T("Type APAGAR below to confirm:"),
                TextWrapping = TextWrapping.Wrap,
            };

            var input = new TextBox
            {
                PlaceholderText = RequiredKeyword,
            };

            var confirmButton = ModalDialog.Button(Localizer.T("Erase and create USB"), () => close(true), accent: true);
            confirmButton.IsEnabled = false;

            input.TextChanged += (_, _) =>
            {
                confirmButton.IsEnabled = string.Equals(input.Text?.Trim(), RequiredKeyword, StringComparison.Ordinal);
            };
            input.KeyDown += (_, e) =>
            {
                if (e.Key == Avalonia.Input.Key.Enter && confirmButton.IsEnabled)
                    close(true);
            };

            var cancelButton = ModalDialog.Button(Localizer.T("Cancel"), () => close(false));
            ModalDialog.FocusWhenShown(input);

            var body = new StackPanel
            {
                Spacing = 12,
                Children = { warning, detailsBorder, prompt, input },
            };

            return ModalDialog.Confirmation(body, confirmButton, cancelButton);
        }, ModalDialog.ConfirmationWidth);
    }
}
