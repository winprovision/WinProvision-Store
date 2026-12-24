// Diálogos do pacote offline (BLOCO-466): progresso com cancelamento, confirmação do que vai rodar e relatório.
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WinProvision.Contracts.Operations;
using WinProvision.Extensions.OfflinePackage;
using WinProvision.Gui.Shared.Dialogs;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.Bundles;

public static class OfflinePackageDialogs
{
    /// <summary>Roda o trabalho com uma janela de andamento; fechá-la ou clicar em Cancelar cancela.</summary>
    public static async Task<T> RunAsync<T>(Control anchor, string title, string message,
        Func<IProgress<OperationProgress>, CancellationToken, Task<T>> work)
    {
        using var cancellation = new CancellationTokenSource();
        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap };
        Action<bool>? close = null;
        var dialog = ModalDialog.ShowAsync<bool>(anchor, title, done =>
        {
            close = done;
            var body = new StackPanel { Spacing = 12, Children = { text, new ProgressBar { IsIndeterminate = true } } };
            return ModalDialog.Confirmation(body, ModalDialog.Button(Localizer.T("Cancel"), () =>
            {
                text.Text = Localizer.T("Canceling...");
                cancellation.Cancel();
            }), null);
        }, ModalDialog.ConfirmationWidth);

        var progress = new Progress<OperationProgress>(step =>
        {
            if (!cancellation.IsCancellationRequested && step.Message is { Length: > 0 } current)
                text.Text = current;
        });
        var task = work(progress, cancellation.Token);
        if (await Task.WhenAny(task, dialog) == dialog)
            cancellation.Cancel();
        else
            close?.Invoke(true);
        return await task;
    }

    public static Task ShowReportAsync(Control anchor, OfflineBuildReport report)
    {
        var lines = report.ZipPath is null
            ? [Localizer.T("No package could be included, so the ZIP file was not created.")]
            : new List<string> { string.Format(Localizer.T("Packages in the ZIP file: {0}"), report.Items.Count) };
        if (report.ZipPath is not null)
            lines.Add(report.Standalone
                ? Localizer.T("To install on a computer without the app, extract the ZIP file and run Instalar.cmd.")
                : Localizer.T("Instalar.cmd was not included: this build of the app cannot carry it."));
        lines.AddRange(report.Items.Where(item => item.Note is not null).Select(item => $"{item.Name}: {item.Note}"));
        if (report.Skipped.Count > 0)
        {
            lines.Add("");
            lines.Add(Localizer.T("Left out:"));
            lines.AddRange(report.Skipped.Select(item => $"{item.Name}: {item.Reason}"));
        }

        return MessageDialog.ShowAsync(anchor, Localizer.T("Export for offline use"), string.Join("\n", lines));
    }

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

    public static Task ShowOutcomesAsync(Control anchor, IReadOnlyList<OfflineOutcome> outcomes)
    {
        var lines = new List<string>
        {
            string.Format(Localizer.T("Completed: {0} of {1}"), outcomes.Count(o => o.Result.IsSuccess), outcomes.Count),
        };
        if (outcomes.Any(o => o.Result.Status == OperationStatus.NeedsReboot))
            lines.Add(Localizer.T("Restart the computer to finish the installation."));
        lines.AddRange(outcomes.Where(o => !o.Result.IsSuccess).Select(o => $"{o.File.Name}: {o.Result.Message ?? o.Result.ErrorCode.ToString()}"));
        return MessageDialog.ShowAsync(anchor, Localizer.T("Install offline package"), string.Join("\n", lines));
    }

    private static TextBlock Text(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Left };
}
