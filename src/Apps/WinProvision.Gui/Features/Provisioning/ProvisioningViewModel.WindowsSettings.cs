using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Contracts.Provisioning;
using WinProvision.Gui.Features.Unattend;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Ajustes do Windows e aplicativos a remover do perfil.</summary>
public sealed partial class ProvisioningViewModel
{
    public ObservableCollection<UnattendToggle> ProfileTweaks { get; } = [];

    public ObservableCollection<UnattendToggle> ProfileApps { get; } = [];

    public string ProfileTweaksSummary => string.Format(System.Globalization.CultureInfo.CurrentCulture,
        Localizer.T("{0} tweaks available · {1} selected"), ProvisioningProfileValidator.ProfileTweaks.Count,
        SystemSettings.Tweaks?.Count ?? 0);

    public string ProfileAppsSummary => string.Format(System.Globalization.CultureInfo.CurrentCulture,
        Localizer.T("{0} apps selected out of {1} available"), SystemSettings.RemovedApps?.Count ?? 0, WindowsCatalogs.Apps.Count);

    [RelayCommand]
    private void RecommendedProfileApps() => SelectProfileApps([.. WindowsCatalogs.Apps.Where(a => a.Recommended).Select(a => a.Id)]);

    [RelayCommand]
    private void ClearProfileApps() => SelectProfileApps([]);

    private void SelectProfileApps(List<string> ids)
    {
        EditSystem(s => s.RemovedApps = ids.Count == 0 ? null : ids);
        ShowWindowsSettings();
    }

    private void ShowWindowsSettings()
    {
        Fill(ProfileTweaks, ProvisioningProfileValidator.ProfileTweaks.Select(t => (t.Id, t.Name)), SystemSettings.Tweaks,
            (id, on) => EditSystem(s => s.Tweaks = Toggle(s.Tweaks, id, on)));
        Fill(ProfileApps, WindowsCatalogs.Apps.Select(a => (a.Id, a.Name)), SystemSettings.RemovedApps,
            (id, on) => EditSystem(s => s.RemovedApps = Toggle(s.RemovedApps, id, on)));
        RaiseWindowsSettings();
    }

    private void RaiseWindowsSettings()
    {
        OnPropertyChanged(nameof(FilteredProfileTweaks));
        OnPropertyChanged(nameof(FilteredProfileApps));
        OnPropertyChanged(nameof(ProfileTweaksSummary));
        OnPropertyChanged(nameof(ProfileAppsSummary));
    }

    private void Fill(ObservableCollection<UnattendToggle> target, IEnumerable<(string Id, string Name)> catalog,
        List<string>? selected, Action<string, bool> change)
    {
        target.Clear();
        foreach (var (id, name) in catalog)
        {
            target.Add(new(id, Localizer.T(name), selected?.Contains(id) == true, (key, on) =>
            {
                change(key, on);
                // Sem refiltrar: a lista visível não pode ser recriada no meio do clique.
                OnPropertyChanged(nameof(ProfileTweaksSummary));
                OnPropertyChanged(nameof(ProfileAppsSummary));
            }));
        }
    }

    private static List<string>? Toggle(List<string>? current, string id, bool on)
    {
        List<string> next = [.. (current ?? []).Where(item => item != id)];
        if (on)
            next.Add(id);
        return next.Count == 0 ? null : next;
    }
}
