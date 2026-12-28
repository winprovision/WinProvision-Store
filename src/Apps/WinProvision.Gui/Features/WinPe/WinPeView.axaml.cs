using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace WinProvision.Gui.Features.WinPe;

/// <summary>
/// Página WinPE. O código-behind apenas inicializa o XAML e conecta os seletores de arquivo/pasta
/// e o diálogo de confirmação destrutiva de pendrive ao <see cref="WinPeViewModel"/>.
/// </summary>
public partial class WinPeView : UserControl
{
    public WinPeView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not WinPeViewModel model)
                return;

            model.PickOpenFile = PickOpenAsync;
            model.PickSaveFile = PickSaveAsync;
            model.PickFolder = PickFolderAsync;
            model.ConfirmUsbErase = candidate => WinPeUsbConfirmDialog.ShowAsync(this, candidate);
        };
    }

    private async Task<string?> PickOpenAsync(string[] patterns)
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
            return null;

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(string.Join(", ", patterns)) { Patterns = patterns }],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private async Task<string?> PickSaveAsync(string suggestedFileName)
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
            return null;

        var extension = Path.GetExtension(suggestedFileName).TrimStart('.');
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = suggestedFileName,
            FileTypeChoices = string.IsNullOrWhiteSpace(extension)
                ? null
                : [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = [$"*.{extension}"] }],
        });
        return file?.TryGetLocalPath();
    }

    private async Task<string?> PickFolderAsync()
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
            return null;

        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            AllowMultiple = false,
        });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }
}
