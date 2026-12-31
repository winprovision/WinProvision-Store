using WinProvision.Contracts.Provisioning;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Gui.Features.Unattend;

/// <summary>Estado do diálogo "Remover bloatware": trabalha sobre uma cópia, que só vale ao aplicar.</summary>
public sealed partial class BloatwarePicker : ObservableObject
{
    private readonly HashSet<string> _selected;
    private string _filter = "";

    public BloatwarePicker(IEnumerable<string> selected)
    {
        _selected = [.. selected];
        Rebuild();
    }

    public ObservableCollection<UnattendToggle> Items { get; } = [];

    /// <summary>Ids marcados, na ordem em que o plano já os guardava.</summary>
    public IReadOnlyList<string> Selected => [.. _selected];

    public string CountText => string.Format(System.Globalization.CultureInfo.CurrentCulture,
        Localizer.T("{0} of {1} apps selected for removal in autounattend.xml"), _selected.Count, WindowsCatalogs.Apps.Count);

    public string Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value ?? ""))
                Rebuild();
        }
    }

    [RelayCommand]
    private void Recommended() => Replace(WindowsCatalogs.Apps.Where(a => a.Recommended).Select(a => a.Id));

    [RelayCommand]
    private void Clear() => Replace([]);

    private void Replace(IEnumerable<string> ids)
    {
        var next = ids.ToList();
        _selected.Clear();
        _selected.UnionWith(next);
        Rebuild();
    }

    private void Rebuild()
    {
        Items.Clear();
        foreach (var app in WindowsCatalogs.Apps.Where(a => a.Name.Contains(_filter, StringComparison.CurrentCultureIgnoreCase)))
        {
            Items.Add(new UnattendToggle(app.Id, Localizer.T(app.Name), _selected.Contains(app.Id), (id, on) =>
            {
                if (on)
                    _selected.Add(id);
                else
                    _selected.Remove(id);
                OnPropertyChanged(nameof(CountText));
            }));
        }

        OnPropertyChanged(nameof(CountText));
    }
}
