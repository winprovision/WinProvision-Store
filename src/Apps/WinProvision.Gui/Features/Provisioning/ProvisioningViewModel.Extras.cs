using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using WinProvision.Contracts.Provisioning;
using WinProvision.Gui.Features.Unattend;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Iniciar, barra, ícones, efeitos visuais, teclado, pesquisa e isolamento de núcleo do perfil.</summary>
public sealed partial class ProvisioningViewModel
{
    public ObservableCollection<UnattendToggle> EffectItems { get; } = [];
    public ObservableCollection<UnattendToggle> DesktopIconChoices { get; } = [];
    public ObservableCollection<UnattendToggle> StartFolderChoices { get; } = [];
    public ObservableCollection<UnattendToggle> StickyFlagChoices { get; } = [];

    private AppearanceSection Look => SelectedProfile.Profile.Appearance;

    public bool ShowProtectedFiles
    {
        get => SystemSettings.Explorer?.ShowProtectedFiles == true;
        set { if (value != ShowProtectedFiles) EditExplorer(e => e.ShowProtectedFiles = value ? true : null); }
    }

    public bool EndTask
    {
        get => Bar?.ShowEndTask == true;
        set
        {
            if (value == EndTask)
                return;
            SetTaskbar(1, 0, bar => bar.ShowEndTask = value ? true : null);
            OnPropertyChanged();
        }
    }

    public bool RemoveStartPins
    {
        get => Look.StartMenu?.RemovePins == true;
        set
        {
            if (value == RemoveStartPins)
                return;
            EditStartMenu(s => s.RemovePins = value ? true : null);
            OnPropertyChanged();
        }
    }

    public bool DisableBing
    {
        get => SystemSettings.DisableBingResults == true;
        set
        {
            if (value == DisableBing)
                return;
            EditExtras(() => SystemSettings.DisableBingResults = value ? true : null);
            OnPropertyChanged();
        }
    }

    public bool DisableCoreIsolation
    {
        get => SystemSettings.DisableCoreIsolation == true;
        set
        {
            if (value == DisableCoreIsolation)
                return;
            EditExtras(() => SystemSettings.DisableCoreIsolation = value ? true : null);
            OnPropertyChanged();
        }
    }

    public bool CustomizeDesktopIcons
    {
        get => Look.DesktopIcons is not null;
        set
        {
            if (value == CustomizeDesktopIcons)
                return;
            EditExtras(() => Look.DesktopIcons = value ? [] : null);
            ShowExtras();
        }
    }

    public bool CustomizeStartFolders
    {
        get => Look.StartMenu?.Folders is not null;
        set
        {
            if (value == CustomizeStartFolders)
                return;
            EditStartMenu(s => s.Folders = value ? [] : null);
            ShowExtras();
        }
    }

    /// <summary>0 não alterar; depois a ordem de <see cref="VisualEffectsMode"/>.</summary>
    public int EffectModeIndex
    {
        get => Look.VisualEffects is { } effects ? (int)effects.Mode + 1 : 0;
        set
        {
            if (value < 0 || value == EffectModeIndex)
                return;
            EditExtras(() => Look.VisualEffects = value == 0 ? null : new() { Mode = (VisualEffectsMode)(value - 1) });
            ShowExtras();
        }
    }

    public bool IsCustomEffects => Look.VisualEffects?.Mode == VisualEffectsMode.Custom;

    /// <summary>0 não alterar, 1 ligada, 2 desligada, 3 tecla desativada.</summary>
    public int NumLockIndex
    {
        get => LockIndex(SystemSettings.Keyboard?.NumLock);
        set => SetLockKey(value, NumLockIndex, (k, v) => k.NumLock = v);
    }

    public int CapsLockIndex
    {
        get => LockIndex(SystemSettings.Keyboard?.CapsLock);
        set => SetLockKey(value, CapsLockIndex, (k, v) => k.CapsLock = v);
    }

    public int ScrollLockIndex
    {
        get => LockIndex(SystemSettings.Keyboard?.ScrollLock);
        set => SetLockKey(value, ScrollLockIndex, (k, v) => k.ScrollLock = v);
    }

    /// <summary>0 não alterar; depois a ordem de <see cref="StickyKeysMode"/>.</summary>
    public int StickyIndex
    {
        get => SystemSettings.Keyboard?.StickyKeys is { } sticky ? (int)sticky.Mode + 1 : 0;
        set
        {
            if (value < 0 || value == StickyIndex)
                return;
            EditKeyboard(k => k.StickyKeys = value == 0 ? null : new() { Mode = (StickyKeysMode)(value - 1) });
            ShowExtras();
        }
    }

    public bool IsCustomSticky => SystemSettings.Keyboard?.StickyKeys?.Mode == StickyKeysMode.Custom;

    private void ShowExtras()
    {
        Fill(EffectItems, WindowsCatalogs.VisualEffects.Select(e => (e, e)), Look.VisualEffects?.Effects,
            (id, on) => EditExtras(() => { if (Look.VisualEffects is { } s) s.Effects = Toggle(s.Effects, id, on); }));
        // A lista vazia tem significado (ocultar tudo): não vira "não alterar".
        Fill(DesktopIconChoices, WindowsCatalogs.DesktopIcons.Select(i => (i.Id, i.Name)), Look.DesktopIcons,
            (id, on) => EditExtras(() => Look.DesktopIcons = Toggle(Look.DesktopIcons, id, on) ?? []));
        Fill(StartFolderChoices, WindowsCatalogs.StartFolders.Select(f => (f.Id, f.Name)), Look.StartMenu?.Folders,
            (id, on) => EditStartMenu(s => s.Folders = Toggle(s.Folders, id, on) ?? []));
        Fill(StickyFlagChoices, WindowsCatalogs.StickyKeyFlags.Select(f => (f, f)), SystemSettings.Keyboard?.StickyKeys?.Flags,
            (id, on) => EditKeyboard(k => { if (k.StickyKeys is { } s) s.Flags = Toggle(s.Flags, id, on); }));

        foreach (var name in (ReadOnlySpan<string>)
            [
                nameof(ShowProtectedFiles), nameof(EndTask), nameof(RemoveStartPins), nameof(DisableBing),
                nameof(DisableCoreIsolation), nameof(CustomizeDesktopIcons), nameof(CustomizeStartFolders), nameof(EffectModeIndex),
                nameof(IsCustomEffects), nameof(NumLockIndex), nameof(CapsLockIndex), nameof(ScrollLockIndex), nameof(StickyIndex),
                nameof(IsCustomSticky), nameof(FilteredDesktopIconChoices),
            ])
            OnPropertyChanged(name);
    }

    private void EditExtras(Action change)
    {
        change();
        Edited();
    }

    private void EditStartMenu(Action<StartMenuSection> change) => EditExtras(() =>
    {
        var section = Look.StartMenu ?? new StartMenuSection();
        change(section);
        Look.StartMenu = section is { RemovePins: null, Folders: null } ? null : section;
    });

    private void EditKeyboard(Action<KeyboardSection> change) => EditExtras(() =>
    {
        var section = SystemSettings.Keyboard ?? new KeyboardSection();
        change(section);
        SystemSettings.Keyboard = section is { NumLock: null, CapsLock: null, ScrollLock: null, StickyKeys: null } ? null : section;
    });

    private static int LockIndex(LockKeyState? state) => state is { } value ? (int)value + 1 : 0;

    private void SetLockKey(int value, int current, Action<KeyboardSection, LockKeyState?> change, [CallerMemberName] string? name = null)
    {
        if (value < 0 || value == current)
            return;
        EditKeyboard(k => change(k, value == 0 ? null : (LockKeyState)(value - 1)));
        OnPropertyChanged(name);
    }
}
