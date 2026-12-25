// Abas 4 a 6 (BLOCO-259): aparência, sistema, aplicativos e scripts.
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Gui.Features.Unattend;

/// <summary>Caixa de seleção de uma lista (ajuste, efeito, ícone ou aplicativo).</summary>
public sealed partial class UnattendToggle(string id, string label, bool isChecked, Action<string, bool> changed) : ObservableObject
{
    private bool _isChecked = isChecked;

    public string Id { get; } = id;
    public string Label { get; } = label;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetProperty(ref _isChecked, value))
                changed(Id, value);
        }
    }
}

public sealed partial class UnattendViewModel
{
    public ObservableCollection<UnattendToggle> Effects { get; } = [];
    public ObservableCollection<UnattendToggle> DesktopIconItems { get; } = [];
    public ObservableCollection<UnattendToggle> StartFolderItems { get; } = [];
    public ObservableCollection<UnattendToggle> Tweaks { get; } = [];
    public ObservableCollection<UnattendToggle> StickyFlags { get; } = [];
    public ObservableCollection<UnattendToggle> Apps { get; } = [];

    private void Look(Func<UnattendAppearanceSection, UnattendAppearanceSection> change, [System.Runtime.CompilerServices.CallerMemberName] string property = "") =>
        Set(p => p with { Appearance = change(p.Appearance) }, property);

    private void Windows(Func<UnattendSystemSection, UnattendSystemSection> change, [System.Runtime.CompilerServices.CallerMemberName] string property = "") =>
        Set(p => p with { System = change(p.System) }, property);

    private void Software(Func<UnattendAppsSection, UnattendAppsSection> change, [System.Runtime.CompilerServices.CallerMemberName] string property = "") =>
        Set(p => p with { AppsAndScripts = change(p.AppsAndScripts) }, property);

    private static IReadOnlyList<string> With(IReadOnlyList<string> list, string id, bool on) =>
        on ? (list.Contains(id) ? list : [.. list, id]) : [.. list.Where(x => x != id)];

    partial void RebuildOtherLists()
    {
        var look = _plan.Appearance;
        var system = _plan.System;
        Rebuild(Effects, UnattendCatalogs.VisualEffects.Select(e => (e, e)), look.CustomEffects,
            (id, on) => Look(a => a with { CustomEffects = With(a.CustomEffects, id, on) }, nameof(Effects)));
        Rebuild(DesktopIconItems, UnattendAppCatalog.DesktopIcons.Select(i => (i.Id, i.Name)), look.DesktopIcons,
            (id, on) => Look(a => a with { DesktopIcons = With(a.DesktopIcons, id, on) }, nameof(DesktopIconItems)));
        Rebuild(StartFolderItems, UnattendAppCatalog.StartFolders.Select(f => (f.Id, f.Name)), look.StartFolders,
            (id, on) => Look(a => a with { StartFolders = With(a.StartFolders, id, on) }, nameof(StartFolderItems)));
        Rebuild(StickyFlags, UnattendCatalogs.StickyKeyFlags.Select(f => (f, f)), system.StickyKeyFlags,
            (id, on) => Windows(s => s with { StickyKeyFlags = With(s.StickyKeyFlags, id, on) }, nameof(StickyFlags)));
        RebuildTweaks();
        RebuildApps();
        _scriptText = CurrentScript()?.Content ?? "";
    }

    private static void Rebuild(ObservableCollection<UnattendToggle> target, IEnumerable<(string Id, string Name)> items,
        IReadOnlyList<string> selected, Action<string, bool> changed)
    {
        target.Clear();
        foreach (var (id, name) in items)
            target.Add(new UnattendToggle(id, Localizer.T(name), selected.Contains(id), changed));
    }

    // ---- 4. Aparência ----

    public IReadOnlyList<UnattendChoice> HiddenFileModes { get; } = Choices(
        (UnattendHiddenFiles.HideHiddenAndSystem, "Keep hidden files hidden"), (UnattendHiddenFiles.ShowHidden, "Show hidden files"),
        (UnattendHiddenFiles.ShowAll, "Show hidden and system files"));
    public IReadOnlyList<UnattendChoice> SearchModes { get; } = Choices(
        (UnattendSearchMode.Box, "Search box"), (UnattendSearchMode.Label, "Icon and label"),
        (UnattendSearchMode.Icon, "Icon only"), (UnattendSearchMode.Hide, "Hidden"));
    public IReadOnlyList<UnattendChoice> PinModes { get; } = Choices(
        (UnattendPinMode.Default, "Windows default"), (UnattendPinMode.RemoveAll, "Remove all pins"));
    public IReadOnlyList<UnattendChoice> Themes { get; } = Choices(
        (UnattendTheme.Default, "Windows default"), (UnattendTheme.Dark, "Dark"), (UnattendTheme.Light, "Light"));
    public IReadOnlyList<UnattendChoice> EffectModes { get; } = Choices(
        (UnattendVisualEffects.Default, "Windows default"), (UnattendVisualEffects.BestAppearance, "Best appearance"),
        (UnattendVisualEffects.BestPerformance, "Best performance"), (UnattendVisualEffects.Custom, "Custom"));

    public UnattendChoice? HiddenFiles
    {
        get => Find(HiddenFileModes, _plan.Appearance.HiddenFiles);
        set { if (value is not null) Look(a => a with { HiddenFiles = (UnattendHiddenFiles)value.Value }); }
    }

    /// <summary>Além dos ocultos, mostra os arquivos protegidos do sistema.</summary>
    public bool ShowProtectedFiles
    {
        get => _plan.Appearance.HiddenFiles == UnattendHiddenFiles.ShowAll;
        set => Look(a => a with { HiddenFiles = value ? UnattendHiddenFiles.ShowAll : UnattendHiddenFiles.ShowHidden });
    }

    public bool ShowExtensions { get => _plan.Appearance.ShowFileExtensions; set => Look(a => a with { ShowFileExtensions = value }); }
    public bool LaunchToThisPc { get => _plan.Appearance.LaunchToThisPc; set => Look(a => a with { LaunchToThisPc = value }); }
    public bool EndTask { get => _plan.Appearance.ShowEndTask; set => Look(a => a with { ShowEndTask = value }); }

    public UnattendChoice? TaskbarSearch
    {
        get => Find(SearchModes, _plan.Appearance.TaskbarSearch);
        set { if (value is not null) Look(a => a with { TaskbarSearch = (UnattendSearchMode)value.Value }); }
    }

    public UnattendChoice? TaskbarIcons
    {
        get => Find(PinModes, _plan.Appearance.TaskbarIcons);
        set { if (value is not null) Look(a => a with { TaskbarIcons = (UnattendPinMode)value.Value }); }
    }

    public UnattendChoice? StartPins
    {
        get => Find(PinModes, _plan.Appearance.StartPins);
        set { if (value is not null) Look(a => a with { StartPins = (UnattendPinMode)value.Value }); }
    }

    public bool DisableWidgets { get => _plan.Appearance.DisableWidgets; set => Look(a => a with { DisableWidgets = value }); }
    public bool HideTaskView { get => _plan.Appearance.HideTaskViewButton; set => Look(a => a with { HideTaskViewButton = value }); }
    public bool LeftTaskbar { get => _plan.Appearance.LeftTaskbar; set => Look(a => a with { LeftTaskbar = value }); }
    public bool DisableBing { get => _plan.Appearance.DisableBingResults; set => Look(a => a with { DisableBingResults = value }); }

    public UnattendChoice? Theme
    {
        get => Find(Themes, _plan.Appearance.Theme);
        set { if (value is not null) Look(a => a with { Theme = (UnattendTheme)value.Value }); }
    }

    public UnattendChoice? EffectMode
    {
        get => Find(EffectModes, _plan.Appearance.VisualEffects);
        set
        {
            if (value is null)
                return;
            Look(a => a with { VisualEffects = (UnattendVisualEffects)value.Value });
            OnPropertyChanged(nameof(IsCustomEffects));
        }
    }

    public bool IsCustomEffects => _plan.Appearance.VisualEffects == UnattendVisualEffects.Custom;

    public bool CustomizeDesktopIcons { get => _plan.Appearance.CustomizeDesktopIcons; set => Look(a => a with { CustomizeDesktopIcons = value }); }
    public bool CustomizeStartFolders { get => _plan.Appearance.CustomizeStartFolders; set => Look(a => a with { CustomizeStartFolders = value }); }

    // ---- 5. Sistema ----

    private UnattendChoice? _tweakFilter;

    public IReadOnlyList<UnattendChoice> ExpressModes { get; } = Choices(
        (UnattendExpressSettings.DisableAll, "Disable all"), (UnattendExpressSettings.EnableAll, "Enable all"),
        (UnattendExpressSettings.Interactive, "Choose during Setup"));
    public IReadOnlyList<UnattendChoice> LockKeyModes { get; } = Choices(
        (UnattendLockKey.Default, "Windows default"), (UnattendLockKey.On, "On at logon"), (UnattendLockKey.Off, "Off at logon"),
        (UnattendLockKey.Disabled, "Key disabled"));
    public IReadOnlyList<UnattendChoice> StickyModes { get; } = Choices(
        (UnattendStickyKeys.Default, "Windows default"), (UnattendStickyKeys.Disabled, "Disabled"), (UnattendStickyKeys.Custom, "Custom"));

    public IReadOnlyList<UnattendChoice> TweakFilters => _tweakFilters ??=
    [
        new("", $"{Localizer.T("All")} ({ListedTweaks.Count})"),
        new(UnattendTweakCategory.Security, Localizer.T("Security")),
        new(UnattendTweakCategory.UpdateAndEdge, Localizer.T("Update and Edge")),
        new(UnattendTweakCategory.Performance, Localizer.T("Performance")),
    ];

    private IReadOnlyList<UnattendChoice>? _tweakFilters;

    public string TweaksSummary => string.Format(System.Globalization.CultureInfo.CurrentCulture,
        Localizer.T("{0} tweaks available · {1} selected"), ListedTweaks.Count,
        ListedTweaks.Count(t => _plan.System.Tweaks.Contains(t.Id)));

    /// <summary>BitLocker, caminhos longos e scripts do PowerShell têm chave própria na etapa: não se repetem na lista.</summary>
    private static IReadOnlyList<UnattendTweak> ListedTweaks { get; } =
        [.. UnattendCatalogs.Tweaks.Where(t => t.Id is not ("PreventDeviceEncryption" or "EnableLongPaths" or "AllowPowerShellScripts"))];

    public UnattendChoice? TweakFilter
    {
        get => _tweakFilter ?? TweakFilters[0];
        set
        {
            if (value is null || value == _tweakFilter)
                return;
            _tweakFilter = value;
            OnPropertyChanged();
            RebuildTweaks();
        }
    }

    private void RebuildTweaks() => Rebuild(Tweaks,
        ListedTweaks.Where(t => _tweakFilter?.Value is not UnattendTweakCategory category || t.Category == category).Select(t => (t.Id, t.Name)),
        _plan.System.Tweaks,
        (id, on) => Windows(s => s with { Tweaks = With(s.Tweaks, id, on) }, nameof(Tweaks)));

    public UnattendChoice? Express
    {
        get => Find(ExpressModes, _plan.System.ExpressSettings);
        set { if (value is not null) Windows(s => s with { ExpressSettings = (UnattendExpressSettings)value.Value }); }
    }

    public UnattendChoice? NumLock
    {
        get => Find(LockKeyModes, _plan.System.NumLock);
        set { if (value is not null) Windows(s => s with { NumLock = (UnattendLockKey)value.Value }); }
    }

    public UnattendChoice? CapsLock
    {
        get => Find(LockKeyModes, _plan.System.CapsLock);
        set { if (value is not null) Windows(s => s with { CapsLock = (UnattendLockKey)value.Value }); }
    }

    public UnattendChoice? ScrollLock
    {
        get => Find(LockKeyModes, _plan.System.ScrollLock);
        set { if (value is not null) Windows(s => s with { ScrollLock = (UnattendLockKey)value.Value }); }
    }

    public UnattendChoice? StickyKeys
    {
        get => Find(StickyModes, _plan.System.StickyKeys);
        set
        {
            if (value is null)
                return;
            Windows(s => s with { StickyKeys = (UnattendStickyKeys)value.Value });
            OnPropertyChanged(nameof(IsCustomSticky));
        }
    }

    public bool IsCustomSticky => _plan.System.StickyKeys == UnattendStickyKeys.Custom;

    // ---- 6. Apps e scripts ----

    private string _appFilter = "";
    private string _scriptText = "";
    private UnattendChoice? _scriptStage;

    public string AppFilter
    {
        get => _appFilter;
        set
        {
            if (SetProperty(ref _appFilter, value ?? ""))
                RebuildApps();
        }
    }

    public string AppsTitle => string.Format(System.Globalization.CultureInfo.CurrentCulture,
        Localizer.T("Remove bloatware ({0} available)"), UnattendAppCatalog.Bloatware.Count);

    public string SelectedAppsText => string.Format(System.Globalization.CultureInfo.CurrentCulture,
        Localizer.T("{0} selected"), _plan.AppsAndScripts.RemovedApps.Count);

    private void RebuildApps()
    {
        Rebuild(Apps,
            UnattendAppCatalog.Bloatware.Where(a => a.Name.Contains(_appFilter, StringComparison.CurrentCultureIgnoreCase)).Select(a => (a.Id, a.Name)),
            _plan.AppsAndScripts.RemovedApps,
            (id, on) =>
            {
                Software(a => a with { RemovedApps = With(a.RemovedApps, id, on) }, nameof(Apps));
                OnPropertyChanged(nameof(SelectedAppsText));
            });
        OnPropertyChanged(nameof(SelectedAppsText));
    }

    /// <summary>Ex.: <c>14 aplicativos selecionados de 60 disponíveis</c>.</summary>
    public string BloatwareSummary => string.Format(System.Globalization.CultureInfo.CurrentCulture,
        Localizer.T("{0} apps selected out of {1} available"), _plan.AppsAndScripts.RemovedApps.Count, UnattendAppCatalog.Bloatware.Count);

    public Func<BloatwarePicker, Task<bool>>? ShowBloatware { get; set; }

    [RelayCommand]
    private async Task ManageBloatwareAsync()
    {
        var picker = new BloatwarePicker(_plan.AppsAndScripts.RemovedApps);
        if (ShowBloatware is not null && await ShowBloatware(picker))
            SelectApps(picker.Selected);
    }

    [RelayCommand]
    private void RecommendedApps() => SelectApps([.. UnattendAppCatalog.Bloatware.Where(a => a.Recommended).Select(a => a.Id)]);

    [RelayCommand]
    private void ClearApps() => SelectApps([]);

    private void SelectApps(IReadOnlyList<string> ids)
    {
        Software(a => a with { RemovedApps = ids }, nameof(Apps));
        RebuildApps();
    }

    public IReadOnlyList<UnattendChoice> ScriptStages { get; } = Choices(
        (UnattendScriptStage.System, "System"), (UnattendScriptStage.DefaultUser, "Default user"),
        (UnattendScriptStage.FirstLogon, "First logon"), (UnattendScriptStage.UserOnce, "Once per user"));
    public IReadOnlyList<UnattendChoice> ScriptTypes { get; } = Choices(
        (UnattendScriptType.Ps1, "PowerShell (.ps1)"), (UnattendScriptType.Cmd, ".cmd"));

    /// <summary>O editor mostra um script por etapa e tipo; vazio remove o script.</summary>
    public UnattendChoice? ScriptStage
    {
        get => _scriptStage ?? ScriptStages[2];
        set
        {
            if (value is null || value == _scriptStage)
                return;
            _scriptStage = value;
            OnPropertyChanged();
            ShowScript();
        }
    }

    private UnattendChoice? _scriptType;

    public UnattendChoice? ScriptType
    {
        get => _scriptType ?? ScriptTypes[0];
        set
        {
            if (value is null || value == _scriptType)
                return;
            _scriptType = value;
            OnPropertyChanged();
            ShowScript();
        }
    }

    private UnattendScript? CurrentScript() => _plan.AppsAndScripts.Scripts.FirstOrDefault(IsEdited);

    private bool IsEdited(UnattendScript script) =>
        script.Stage == (UnattendScriptStage)ScriptStage!.Value && script.Type == (UnattendScriptType)ScriptType!.Value;

    private void ShowScript()
    {
        _scriptText = CurrentScript()?.Content ?? "";
        OnPropertyChanged(nameof(ScriptText));
    }

    public string ScriptText
    {
        get => _scriptText;
        set
        {
            var text = value ?? "";
            var current = CurrentScript();
            if (text == (current?.Content ?? ""))
                return;

            _scriptText = text;
            var edited = text.Trim().Length == 0
                ? null
                : new UnattendScript((UnattendScriptStage)ScriptStage!.Value, (UnattendScriptType)ScriptType!.Value, text);
            Software(a => a with
            {
                Scripts = current is null
                    ? (edited is null ? a.Scripts : [.. a.Scripts, edited])
                    : [.. a.Scripts.Select(s => ReferenceEquals(s, current) ? edited : s).OfType<UnattendScript>()],
            });
        }
    }

    [RelayCommand]
    private void InsertWinProvision() => InsertWinProvision(null);

    /// <summary>Acrescenta ao FirstLogon a chamada do WinProvision para o perfil indicado (arquivo ou Gist).</summary>
    public void InsertWinProvision(string? profileSource)
    {
        var next = UnattendFirstLogonBuilder.InsertWinProvision(_plan, profileSource);
        Set(_ => next, nameof(Plan));
        _scriptStage = ScriptStages[2];
        _scriptType = ScriptTypes[0];
        OnPropertyChanged(nameof(ScriptStage));
        OnPropertyChanged(nameof(ScriptType));
        ShowScript();
        StatusMessage = Localizer.T("WinProvision will run at first logon.");
    }

    public bool RestartExplorer { get => _plan.AppsAndScripts.RestartExplorer; set => Software(a => a with { RestartExplorer = value }); }
    public string AppLockerXml { get => _plan.AppsAndScripts.AppLockerPolicyXml; set => Software(a => a with { AppLockerPolicyXml = value ?? "" }); }

    // Um componente extra pela tela; os demais (vindos de um XML importado) são preservados.
    public IReadOnlyList<string> Passes => UnattendCatalogs.ComponentPasses;

    private UnattendComponent? FirstComponent => _plan.AppsAndScripts.ExtraComponents.Count > 0 ? _plan.AppsAndScripts.ExtraComponents[0] : null;

    public string ComponentName { get => FirstComponent?.Name ?? ""; set => Component(c => c with { Name = value?.Trim() ?? "" }); }
    public string ComponentPass { get => FirstComponent?.Pass ?? "specialize"; set { if (value is not null) Component(c => c with { Pass = value }); } }
    public string ComponentXml { get => FirstComponent?.Xml ?? ""; set => Component(c => c with { Xml = value ?? "" }); }

    private void Component(Func<UnattendComponent, UnattendComponent> change, [System.Runtime.CompilerServices.CallerMemberName] string property = "") =>
        Software(a =>
        {
            var current = FirstComponent ?? new UnattendComponent("", "specialize", "");
            var next = change(current);
            if (next == current)
                return a;
            var rest = a.ExtraComponents.Skip(1);
            return a with { ExtraComponents = next.Name.Length == 0 && next.Xml.Length == 0 ? [.. rest] : [next, .. rest] };
        }, property);
}
