// Seletores de arquivo e diálogos do arquivo de resposta, ligados pela tela que hospeda o UnattendViewModel.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using WinProvision.Gui.Shared.Dialogs;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.Unattend;

/// <summary>
/// Liga o <see cref="UnattendViewModel"/> aos seletores de arquivo e aos diálogos de uma tela hospedeira. O modelo não
/// conhece a tela: a Provisionamento passa a si mesma como âncora.
/// </summary>
public static class UnattendDialogs
{
    public static void Attach(UnattendViewModel model, Control anchor)
    {
        model.PickImport = () => PickImportAsync(anchor);
        model.PickSave = (name, extension) => PickSaveAsync(anchor, name, extension);
        model.ShowPreview = () => ShowTextAsync(anchor, Localizer.T("XML preview"), model.PreviewText());
        model.ShowPeScript = () => ShowTextAsync(anchor, Localizer.T("pe.cmd preview"), model.PeScriptText());
        model.EditAccountDialog = editor => EditAccountAsync(anchor, editor);
        model.ShowBloatware = picker => ShowBloatwareAsync(anchor, picker);
        model.ShowAccounts = () => ShowAccountsAsync(anchor, model);
        model.CopyText = async text =>
        {
            if (TopLevel.GetTopLevel(anchor)?.Clipboard is { } clipboard)
                await clipboard.SetTextAsync(text);
        };
    }

    private static async Task<string?> PickImportAsync(Control anchor)
    {
        if (TopLevel.GetTopLevel(anchor) is not { } top)
            return null;

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            FileTypeFilter = [new FilePickerFileType("XML") { Patterns = ["*.xml"] }],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private static async Task<string?> PickSaveAsync(Control anchor, string name, string extension)
    {
        if (TopLevel.GetTopLevel(anchor) is not { } top)
            return null;

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = name,
            FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = [$"*.{extension}"] }],
        });
        return file?.TryGetLocalPath();
    }

    private static Task ShowTextAsync(Control anchor, string title, string text) =>
        ModalDialog.ShowAsync<bool>(anchor, title, close =>
        {
            var box = new TextBox
            {
                Text = text,
                IsReadOnly = true,
                AcceptsReturn = true,
                Height = 420,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
            };
            var copy = ModalDialog.Button(Localizer.T("Copy"), async () =>
            {
                if (TopLevel.GetTopLevel(anchor)?.Clipboard is { } clipboard)
                    await clipboard.SetTextAsync(text);
            });
            var done = ModalDialog.Button("OK", () => close(true), accent: true);
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 8,
                Children = { copy, done },
            };
            return new StackPanel { Margin = new Thickness(16, 4, 16, 16), Spacing = 12, Children = { box, buttons } };
        }, maxWidth: 860);

    private static async Task<bool> ShowBloatwareAsync(Control anchor, BloatwarePicker picker) =>
        await ModalDialog.ShowAsync<bool>(anchor, Localizer.T("Remove bloatware"), close =>
        {
            var view = new BloatwareDialogView { DataContext = picker };
            view.Closed += applied => close(applied);
            return view;
        }, maxWidth: 720, maxHeight: 640, fitContent: false);

    private static Task ShowAccountsAsync(Control anchor, UnattendViewModel model) =>
        ModalDialog.ShowAsync<bool>(anchor, Localizer.T("Accounts, network and virtual machine"), close =>
        {
            var view = new UnattendAccountsDialogView { DataContext = model };
            view.Closed += () => close(true);
            return view;
        }, maxWidth: 820, maxHeight: 760, fitContent: false);

    private static async Task<bool> EditAccountAsync(Control anchor, UnattendAccountEditor editor) =>
        await ModalDialog.ShowAsync<bool>(anchor, Localizer.T("Local account"), close =>
        {
            var view = new UnattendAccountEditorView { DataContext = editor };
            view.Closed += saved => close(saved);
            return view;
        }, ModalDialog.ConfirmationWidth);
}
