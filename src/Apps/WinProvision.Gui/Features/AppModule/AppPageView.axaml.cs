using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using WinProvision.Gui.Shared.Dialogs;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.AppModule;

public sealed partial class AppPageView : UserControl
{
    public AppPageView()
    {
        AvaloniaXamlLoader.Load(this);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not AppViewModel model)
                return;

            model.PickFile = PickFileAsync;
            model.PickFolder = PickFolderAsync;
            model.Confirm = () => MessageDialog.ShowAsync(this, Localizer.T("Apply to this PC"),
                Localizer.T("The chosen settings, collection and Office will be applied to this computer now. Continue?"),
                Localizer.T("Apply to this PC"));
        };
    }

    private async Task<string?> PickFileAsync(string title, string[] patterns)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return null;

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(string.Join(", ", patterns)) { Patterns = patterns }],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private async Task<string?> PickFolderAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return null;

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Localizer.T("Select destination folder"),
            AllowMultiple = false,
        });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }
}
