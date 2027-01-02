using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using WinProvision.Gui.Features.AppModule;
using WinProvision.Gui.Features.Unattend;
using WinProvision.Gui.Features.WinPe;
using WinProvision.Gui.Shared.Dialogs;
using WinProvision.Gui.Shell;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>
/// Monta as cinco abas uma vez só (o estado de cada uma sobrevive à troca) e liga os diálogos e seletores de arquivo.
/// Os ligados são ancorados aqui, e não nas abas: uma exportação pode partir de uma aba enquanto a dona do comando está fora da tela.
/// </summary>
public sealed partial class ProvisioningHubView : UserControl
{
    public ProvisioningHubView(ProvisioningHubViewModel model)
    {
        InitializeComponent();
        Model = model;
        DataContext = model;

        Attach(model.Settings);
        Attach(model.App);
        Attach(model.WinPe);

        var media = new WinPeView { DataContext = model.WinPe };
        media.FindControl<ContentControl>("CardsHost")!.Content = new ProvisioningMediaCardsView { DataContext = model };
        media.FindControl<ContentControl>("AppHost")!.Content = new ProvisioningMediaAppView { DataContext = model };
        media.FindControl<ContentControl>("WarningHost")!.Content = new ProvisioningMediaWarningView { DataContext = model };
        media.FindControl<ContentControl>("ExportsHost")!.Content = new ProvisioningExportsView { DataContext = model };

        // Criadas uma vez; só a aba escolhida fica na árvore, como num TabControl.
        Control[] views =
        [
            new WinPeConfigView { DataContext = model.WinPe },
            new ProvisioningWindowsView { DataContext = model },
            new ProvisioningPageView { DataContext = model.Settings },
            new AppPageView { DataContext = model },
            media,
        ];
        var host = this.FindControl<ContentControl>("TabHost")!;
        host.Content = views[model.SelectedTab];
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ProvisioningHubViewModel.SelectedTab))
                host.Content = views[model.SelectedTab];
        };
    }

    public ProvisioningHubViewModel Model { get; }

    private void Attach(ProvisioningViewModel model)
    {
        model.Confirm = (title, message, label) => MessageDialog.ShowAsync(this, title, message, label);
        model.Prompt = PromptAsync;
        model.PickOpen = patterns => PickOpenAsync(null, patterns);
        model.PickSave = PickSaveAsync;
        model.OpenLogs = () => (TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel)?.Navigate(NavKeys.Logs);
        UnattendDialogs.Attach(model.Unattend, this);
        model.CopyText = async text =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                await clipboard.SetTextAsync(text);
        };
    }

    private void Attach(AppViewModel model)
    {
        model.PickFile = PickOpenAsync;
        model.PickFolder = PickFolderAsync;
        model.Confirm = () => MessageDialog.ShowAsync(this, Localizer.T("Apply to this PC"),
            Localizer.T("The chosen settings, collection and Office will be applied to this computer now. Continue?"),
            Localizer.T("Apply to this PC"));
        model.OpenOffice = () => (TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel)?.Navigate(NavKeys.Office);
    }

    private void Attach(WinPeViewModel model)
    {
        model.PickOpenFile = patterns => PickOpenAsync(null, patterns);
        model.PickSaveFile = PickSaveAsync;
        model.PickFolder = PickFolderAsync;
        model.ConfirmUsbErase = candidate => WinPeUsbConfirmDialog.ShowAsync(this, candidate);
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

    private async Task<string?> PickOpenAsync(string? title, string[] patterns)
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
            return null;

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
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
            Title = Localizer.T("Select destination folder"),
            AllowMultiple = false,
        });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }
}
