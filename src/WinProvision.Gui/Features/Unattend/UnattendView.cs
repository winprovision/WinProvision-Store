// Liga a página aos seletores de arquivo e aos diálogos; o layout está em UnattendPageView.axaml.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using WinProvision.Gui.Shared.Dialogs;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.Unattend;

public sealed class UnattendView : UserControl
{
    public UnattendView()
    {
        Model = new UnattendViewModel
        {
            PickImport = PickImportAsync,
            PickSave = PickSaveAsync,
            ShowPreview = ShowPreviewAsync,
            EditAccountDialog = EditAccountAsync,
        };
        Content = new UnattendPageView { DataContext = Model };
    }

    public UnattendViewModel Model { get; }

    private async Task<string?> PickImportAsync()
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
            return null;

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            FileTypeFilter = [new FilePickerFileType("XML") { Patterns = ["*.xml"] }],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private async Task<string?> PickSaveAsync(string name, string extension)
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
            return null;

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = name,
            FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = [$"*.{extension}"] }],
        });
        return file?.TryGetLocalPath();
    }

    private Task ShowPreviewAsync() =>
        ModalDialog.ShowAsync<bool>(this, Localizer.T("XML preview"), close =>
        {
            var text = Model.PreviewText();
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
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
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

    private async Task<bool> EditAccountAsync(UnattendAccountEditor editor) =>
        await ModalDialog.ShowAsync<bool>(this, Localizer.T("Local account"), close =>
        {
            var view = new UnattendAccountEditorView { DataContext = editor };
            view.Closed += saved => close(saved);
            return view;
        }, ModalDialog.ConfirmationWidth);
}
