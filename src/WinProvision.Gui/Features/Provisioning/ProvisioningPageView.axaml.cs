using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using WinProvision.Gui.Features.Unattend;
using WinProvision.Gui.Shared.Dialogs;
using WinProvision.Gui.Shell;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;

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
            model.PickFolder = PickFolderAsync;
            model.PickPackage = PickPackageAsync;
            model.ShowOffice = () => ShowOfficeAsync(model);
            model.OpenHistory = () => (TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel)?.Navigate(NavKeys.History);
            model.OpenLogs = () => (TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel)?.Navigate(NavKeys.Logs);
            UnattendDialogs.Attach(model.Unattend, this);
            model.CopyText = async text =>
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                    await clipboard.SetTextAsync(text);
            };

            MountStep(model.StepIndex);
            model.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ProvisioningViewModel.StepIndex))
                    MountStep(model.StepIndex);
            };
        };
    }

    private void MountStep(int stepIndex)
    {
        StepHost.Content = stepIndex switch
        {
            ProvisioningViewModel.ProfilesStep => new ProvisioningProfilesView(),
            ProvisioningViewModel.InstallStep => new ProvisioningInstallView(),
            ProvisioningViewModel.DiskStep => new ProvisioningDiskView(),
            ProvisioningViewModel.PersonalizationStep => new ProvisioningAppearanceView(),
            ProvisioningViewModel.SystemStep => new ProvisioningGeneralView(),
            ProvisioningViewModel.SoftwareStep => new ProvisioningAppsView(),
            _ => new ProvisioningApplyView(),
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

    private Task<ProfilePackage?> PickPackageAsync() =>
        ModalDialog.ShowAsync<ProfilePackage?>(this, Localizer.T("Add package"), close =>
        {
            var provider = new ComboBox
            {
                ItemsSource = ProvisioningViewModel.PackageProviders.Select(item => item.Label).ToList(),
                SelectedIndex = 0,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            };
            var id = new TextBox { PlaceholderText = Localizer.T("Package identifier") };
            var name = new TextBox { PlaceholderText = Localizer.T("Display name (optional)") };
            ModalDialog.FocusWhenShown(id);
            var body = new StackPanel { Spacing = 8, Children = { provider, id, name } };
            void Add() => close(new ProfilePackage
            {
                Provider = ProvisioningViewModel.PackageProviders[Math.Max(0, provider.SelectedIndex)].Key,
                Id = id.Text?.Trim() ?? "",
                DisplayName = string.IsNullOrWhiteSpace(name.Text) ? null : name.Text.Trim(),
            });
            return ModalDialog.Confirmation(body,
                ModalDialog.Button(Localizer.T("Add"), Add, accent: true),
                ModalDialog.Button(Localizer.T("Cancel"), () => close(null)));
        }, ModalDialog.ConfirmationWidth);

    private async Task<bool> ShowOfficeAsync(ProvisioningViewModel model) =>
        await ModalDialog.ShowAsync<bool>(this, Localizer.T("Configure Microsoft Office"), close =>
        {
            var view = new OfficeDialogView { DataContext = model };
            view.Closed += saved => close(saved);
            return view;
        }, maxWidth: 640, maxHeight: 760);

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

    private async Task<string?> PickFolderAsync()
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
            return null;

        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }
}
