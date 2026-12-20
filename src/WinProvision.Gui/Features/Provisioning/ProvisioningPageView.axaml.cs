using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using WinProvision.Gui.Shared.Dialogs;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Liga a página aos diálogos, aos seletores de arquivo e à área de transferência.</summary>
public sealed partial class ProvisioningPageView : UserControl
{
    public ProvisioningPageView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not ProvisioningViewModel model)
                return;

            model.Confirm = (title, message, label) => MessageDialog.ShowAsync(this, title, message, label);
            model.Prompt = PromptAsync;
            model.PickOpen = PickOpenAsync;
            model.PickSave = PickSaveAsync;
            model.CopyText = async text =>
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                    await clipboard.SetTextAsync(text);
            };
        };
    }

    private Task<string?> PromptAsync(string title, string label, string initial) =>
        ModalDialog.ShowAsync<string?>(this, title, close =>
        {
            var box = new TextBox { Text = initial };
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Avalonia.Input.Key.Enter)
                    close(box.Text);
            };
            ModalDialog.FocusWhenShown(box);
            var body = new StackPanel { Spacing = 6, Children = { new TextBlock { Text = label }, box } };
            return ModalDialog.Confirmation(body,
                ModalDialog.Button("OK", () => close(box.Text), accent: true),
                ModalDialog.Button(Localizer.T("Cancel"), () => close(null)));
        }, ModalDialog.ConfirmationWidth);

    private async Task<string?> PickOpenAsync(string[] patterns)
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
            return null;

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            FileTypeFilter = [new FilePickerFileType(string.Join(", ", patterns)) { Patterns = patterns }],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private async Task<string?> PickSaveAsync(string name)
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
            return null;

        var extension = Path.GetExtension(name).TrimStart('.');
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = name,
            FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = [$"*.{extension}"] }],
        });
        return file?.TryGetLocalPath();
    }
}
