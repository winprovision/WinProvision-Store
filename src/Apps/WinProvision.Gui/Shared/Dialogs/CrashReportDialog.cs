using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using WinProvision.Core.Diagnostics;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Shared.Dialogs;

/// <summary>
/// Exibe um relatório de falha sanitizado com ações para copiar o texto ou abrir um chamado no GitHub.
/// </summary>
public static class CrashReportDialog
{
    private const string IssueUrl = "https://github.com/winprovision/WinProvision-Store/issues/new?template=bug.yml";

    public static Task ShowAsync(Control anchor, string reportText, string? savedPath = null) =>
        ModalDialog.ShowAsync<bool>(anchor, Localizer.T("Unexpected error"), close =>
        {
            var panel = new StackPanel { Spacing = 10 };

            panel.Children.Add(new TextBlock
            {
                Text = Localizer.T("WinProvision Store hit an unexpected error. The report below was sanitized to remove personal paths and tokens."),
                TextWrapping = TextWrapping.Wrap,
            });

            if (!string.IsNullOrWhiteSpace(savedPath))
            {
                panel.Children.Add(new TextBlock
                {
                    Text = Localizer.T("Saved to: ") + LogSanitizer.Sanitize(savedPath),
                    FontSize = 12,
                    Opacity = 0.75,
                    TextWrapping = TextWrapping.Wrap,
                });
            }

            panel.Children.Add(new TextBox
            {
                Text = reportText,
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.NoWrap,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New, monospace"),
                FontSize = 12,
                MinHeight = 220,
                MaxHeight = 360,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            });

            var copyButton = ModalDialog.Button(Localizer.T("Copy report"), () => _ = CopyAsync(anchor, reportText));
            var reportButton = ModalDialog.Button(Localizer.T("Report on GitHub"), OpenIssuePage, accent: true);
            var closeButton = ModalDialog.Button(Localizer.T("Close"), () => close(false));
            ModalDialog.FocusWhenShown(closeButton);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Right,
                Children = { copyButton, reportButton, closeButton },
            };

            var footer = new Border
            {
                Padding = new Thickness(24, 16),
                CornerRadius = new CornerRadius(0, 0, 8, 8),
                Child = actions,
            };
            footer.Bind(Border.BackgroundProperty, footer.GetResourceObservable("AppDialogDarkBackground"));
            DockPanel.SetDock(footer, Dock.Bottom);

            return new DockPanel
            {
                Children =
                {
                    footer,
                    new Border { Padding = new Thickness(24, 8, 24, 16), Child = panel },
                },
            };
        }, ModalDialog.OptionsWidth, 640);

    private static async Task CopyAsync(Control anchor, string reportText)
    {
        try
        {
            if (TopLevel.GetTopLevel(anchor)?.Clipboard is { } clipboard)
                await clipboard.SetTextAsync(reportText);
        }
        catch
        {
            // Ignora erro ao acessar a área de transferência em ambientes restritos.
        }
    }

    private static void OpenIssuePage()
    {
        try
        {
            Process.Start(new ProcessStartInfo(IssueUrl) { UseShellExecute = true })?.Dispose();
        }
        catch
        {
            // Ignora falha ao abrir o navegador padrão.
        }
    }
}
