// Página Office sobre o molde único das extensões (BLOCO-87): só liga diálogos, seletores e preferências.
using WinProvision.Platform.Localization;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using WinProvision.Contracts.Settings;
using WinProvision.Gui.Shared.Controls;
using WinProvision.Gui.Shared.Dialogs;

namespace WinProvision.Gui.Features.Office;

public sealed class OfficeView : UserControl
{
    private readonly OfficeViewModel _model;
    private readonly ISettingsStore? _settings;
    private readonly SemaphoreSlim _saving = new(1, 1);
    private bool _inDialog;

    public OfficeView(OfficeActions actions, ISettingsStore? settings, string? toolUrl, string? toolSha256)
    {
        _settings = settings;
        _model = new OfficeViewModel(
            actions, message => MessageDialog.ShowAsync(this, Localizer.T("Install Office"), message, Localizer.T("Install")), toolUrl, toolSha256)
        {
            ConfirmRemoval = message => MessageDialog.ShowAsync(this, Localizer.T("Remove Office"), message, Localizer.T("Remove")),
            PickExportPath = PickExportAsync,
            PickDownloadFolder = PickFolderAsync,
        };
        _model.OpenSettings = () => _ = ShowOptionsAsync();
        _model.OpenPreview = () => _ = ShowPreviewAsync();
        Content = new OfficePageView { DataContext = _model };
        _ = LoadSettingsAsync();
    }

    public OfficeViewModel Model => _model;

    private async Task ShowPreviewAsync()
    {
        _model.StatusMessage = "";
        await ModalDialog.ShowAsync<bool>(this, Localizer.T("configuration.xml preview"), close =>
        {
            var view = new OfficeXmlPreviewView { DataContext = _model };
            view.Closed += () => close(true);
            return view;
        }, maxWidth: 760);
    }

    private async Task<string?> PickExportAsync()
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
            return null;

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = "configuration.xml",
            FileTypeChoices = [new FilePickerFileType("XML") { Patterns = ["*.xml"] }],
        });
        return file?.TryGetLocalPath();
    }

    private async Task<string?> PickFolderAsync()
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
            return null;

        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions());
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private async Task LoadSettingsAsync()
    {
        if (_settings is not null && (await _settings.LoadAsync()).Value is { } stored)
        {
            _model.Load(stored.Office);
            _model.StatusMessage = Localizer.T("Settings loaded.");
        }

        _model.Refresh();
        // Só depois da leitura: daqui em diante, o que o painel lateral mudar fica gravado.
        _model.PropertyChanged += (_, e) =>
        {
            if (!_inDialog && e.PropertyName is nameof(OfficeViewModel.SelectedProduct) or nameof(OfficeViewModel.SelectedChannel)
                or nameof(OfficeViewModel.SelectedArchitecture) or nameof(OfficeViewModel.SelectedLanguage)
                or nameof(OfficeViewModel.UpdatesEnabled))
                _ = SaveSettingsAsync();
        };
    }

    private async Task SaveSettingsAsync()
    {
        if (_settings is null)
            return;

        await _saving.WaitAsync();
        try
        {
            if ((await _settings.LoadAsync()).Value is not { } stored)
                return;

            var saved = await _settings.SaveAsync(stored with { Office = _model.ToSettings() });
            if (!saved.IsSuccess)
                _model.StatusMessage = Localizer.T("Could not save the options: ") + saved.Message;
        }
        finally
        {
            _saving.Release();
        }
    }

    private enum AdvancedResult { Cancel, Apply, Download }

    /// <summary>"Opções avançadas": sem aplicar (Cancelar, Esc ou fechar), tudo volta ao que era.</summary>
    private async Task ShowOptionsAsync()
    {
        var before = _model.CaptureAdvanced();
        var (url, hash) = (_model.ToolUrl, _model.ToolSha256);
        _inDialog = true;
        var result = await ModalDialog.ShowAsync<AdvancedResult>(this, Localizer.T("Advanced Office options"), close =>
        {
            var view = new OfficeAdvancedOptionsView { DataContext = _model };
            view.Canceled += () => close(AdvancedResult.Cancel);
            view.Applied += () => close(AdvancedResult.Apply);
            view.DownloadRequested += () => close(AdvancedResult.Download);
            return view;
        }, maxWidth: 760);

        if (result == AdvancedResult.Cancel)
        {
            _model.ApplyAdvanced(before);
            (_model.ToolUrl, _model.ToolSha256) = (url, hash);
        }

        _inDialog = false;
        if (result == AdvancedResult.Cancel)
            return;

        await SaveSettingsAsync();
        if (result == AdvancedResult.Download && _model.DownloadCommand is { } download)
            await download.ExecuteAsync(null);
    }
}
