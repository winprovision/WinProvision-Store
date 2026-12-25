// Confirmação do pacote offline (BLOCO-466): o que vai rodar. Andamento e resultado ficam no painel de operações.
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WinProvision.Extensions.OfflinePackage;
using WinProvision.Gui.Shared.Dialogs;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.Bundles;

public static class OfflinePackageDialogs
{
    /// <summary>Devolve nulo para não instalar; senão, se os instaladores sem assinatura foram aceitos.</summary>
    public static async Task<bool?> ConfirmInstallAsync(Control anchor, IReadOnlyList<OfflineStep> steps) =>
        await ModalDialog.ShowAsync<bool?>(anchor, Localizer.T("Install offline package"), close =>
        {
            var list = new StackPanel { Spacing = 8 };
            list.Children.Add(Text(Localizer.T("These programs will run on this computer. Only continue if you trust where the ZIP file came from.")));
            foreach (var step in steps)
            {
                var signature = step.File.Signer is { } signer
                    ? string.Format(Localizer.T("Signed by {0}"), signer)
                    : Localizer.T("No digital signature");
                var parts = new List<string> { step.File.Publisher ?? Localizer.T("Unknown publisher"), signature };
                if (step.IsDependency)
                    parts.Add(Localizer.T("Dependency"));
                if (step.File.Installed)
                    parts.Add(Localizer.T("Already installed"));
                var name = Text($"{step.File.Name} {step.File.Version}");
                name.FontWeight = FontWeight.SemiBold;
                list.Children.Add(new StackPanel { Spacing = 2, Children = { name, Text(string.Join("  ·  ", parts)) } });
            }

            var accept = new CheckBox { Content = Localizer.T("Run installers that have no digital signature") };
            if (steps.Any(step => step.File.Signer is null && !step.File.Installed))
                list.Children.Add(accept);

            var cancel = ModalDialog.Button(Localizer.T("Cancel"), () => close(null));
            ModalDialog.FocusWhenShown(cancel);
            return ModalDialog.Confirmation(list, ModalDialog.Button(Localizer.T("Install"), () => close(accept.IsChecked == true), accent: true), cancel);
        }, ModalDialog.ConfirmationWidth);

    private static TextBlock Text(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Left };
}
