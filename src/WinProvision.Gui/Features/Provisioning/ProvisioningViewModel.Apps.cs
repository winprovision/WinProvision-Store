using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Orchestration;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Cartão de pacote do perfil; desligado, sai do <c>profile.json</c> mas continua na tela.</summary>
public sealed record AppCard(
    string Name, string Id, string Provider, string ProviderIconId, bool IsEnabled, IRelayCommand Toggle, IRelayCommand Remove);

/// <summary>Aba 4: pacotes do perfil e atalhos dos módulos vinculados.</summary>
public sealed partial class ProvisioningViewModel
{
    public ObservableCollection<AppCard> Apps { get; } = [];

    [ObservableProperty] private string _packageFilter = "";

    /// <summary>Diálogo de novo pacote; <c>null</c> se cancelar.</summary>
    public Func<Task<ProfilePackage?>>? PickPackage { get; set; }

    public Action? OpenOffice { get; set; }

    public Action? OpenScripts { get; set; }

    public string SelectedCount => string.Format(Localizer.T("{0} packages chosen"), SelectedProfile.Profile.Software.Packages.Count);

    partial void OnPackageFilterChanged(string value) => ShowApps();

    partial void ShowApps()
    {
        var enabled = SelectedProfile.Profile.Software.Packages.Select(package => (Package: package, Enabled: true));
        var disabled = SelectedProfile.Link.DisabledPackages.Select(package => (Package: package, Enabled: false));

        Apps.Clear();
        foreach (var (package, on) in enabled.Concat(disabled)
                     .OrderBy(item => item.Package.DisplayName ?? item.Package.Id, StringComparer.CurrentCultureIgnoreCase))
        {
            var (label, icon) = package.Provider switch
            {
                "choco" => ("Chocolatey", ProviderIds.Chocolatey),
                "store" => ("Store", ProviderIds.MicrosoftStore),
                _ => ("WinGet", ProviderIds.WinGet),
            };
            var name = package.DisplayName ?? package.Id ?? "";
            var text = $"{name} {package.Id} {label}";
            if (!text.Contains(PackageFilter, StringComparison.CurrentCultureIgnoreCase)
                || !text.Contains(_search, StringComparison.CurrentCultureIgnoreCase))
                continue;

            var target = package;
            Apps.Add(new(name, package.Id ?? "", label, icon, on,
                new RelayCommand(() => TogglePackage(target)), new RelayCommand(() => RemovePackage(target))));
        }

        OnPropertyChanged(nameof(SelectedCount));
    }

    [RelayCommand]
    private async Task AddPackageAsync()
    {
        if (PickPackage is not null && await PickPackage() is { } package)
            AddPackage(package);
    }

    public void AddPackage(ProfilePackage package)
    {
        var probe = ProvisioningLibrary.NewProfile("probe");
        probe.Software.Packages = [package];
        var errors = ProvisioningProfileValidator.Validate(probe);
        if (errors.Count > 0)
        {
            StatusMessage = string.Join(" ", errors);
            return;
        }

        var known = SelectedProfile.Profile.Software.Packages.Concat(SelectedProfile.Link.DisabledPackages);
        if (known.Any(p => p.Provider == package.Provider && string.Equals(p.Id, package.Id, StringComparison.OrdinalIgnoreCase)))
        {
            StatusMessage = string.Format(Localizer.T("{0} is already in the profile."), package.Id);
            return;
        }

        SelectedProfile.Profile.Software.Packages.Add(package);
        PackagesChanged();
    }

    private void TogglePackage(ProfilePackage package)
    {
        var enabled = SelectedProfile.Profile.Software.Packages;
        var disabled = SelectedProfile.Link.DisabledPackages;
        if (enabled.Remove(package))
            disabled.Add(package);
        else if (disabled.Remove(package))
            enabled.Add(package);
        PackagesChanged();
    }

    private void RemovePackage(ProfilePackage package)
    {
        SelectedProfile.Profile.Software.Packages.Remove(package);
        SelectedProfile.Link.DisabledPackages.Remove(package);
        PackagesChanged();
    }

    private void PackagesChanged()
    {
        Edited();
        ShowApps();
    }

    [RelayCommand]
    private void ConfigureOffice() => OpenOffice?.Invoke();

    [RelayCommand]
    private void EditScripts() => OpenScripts?.Invoke();
}
