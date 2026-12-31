using WinProvision.Providers.Provisioning.Profile;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>
/// BLOCO-353: fonte única. O que existe no perfil e no <see cref="UnattendPlan"/> é editado só no perfil e projetado no
/// plano, para o <c>autounattend.xml</c> e a CLI nunca discordarem.
/// </summary>
public sealed partial class ProvisioningViewModel
{
    private const string LongPathsTweak = "EnableLongPaths";
    private const string PowerShellTweak = "AllowPowerShellScripts";

    private void ProjectToPlan()
    {
        var profile = SelectedProfile.Profile;
        var bar = profile.Appearance.Taskbar;
        var explorer = profile.System.Explorer;
        var start = profile.Appearance.StartMenu;
        var effects = profile.Appearance.VisualEffects;
        var keyboard = profile.System.Keyboard;

        Unattend.Mirror(plan => plan with
        {
            Appearance = plan.Appearance with
            {
                Theme = profile.Appearance.Theme?.AppsMode switch
                {
                    ThemeMode.Dark => UnattendTheme.Dark,
                    ThemeMode.Light => UnattendTheme.Light,
                    _ => UnattendTheme.Default,
                },
                LeftTaskbar = bar?.Alignment == TaskbarAlignment.Left,
                DisableWidgets = bar?.ShowWidgets == false,
                HideTaskViewButton = bar?.ShowTaskView == false,
                TaskbarSearch = bar?.Search switch
                {
                    TaskbarSearch.Hidden => UnattendSearchMode.Hide,
                    TaskbarSearch.Icon => UnattendSearchMode.Icon,
                    TaskbarSearch.IconAndLabel => UnattendSearchMode.Label,
                    _ => UnattendSearchMode.Box,
                },
                ShowFileExtensions = explorer?.ShowFileExtensions == true,
                LaunchToThisPc = explorer?.OpenExplorerToThisPc == true,
                HiddenFiles = explorer?.ShowHiddenFiles != true ? UnattendHiddenFiles.HideHiddenAndSystem
                    : explorer.ShowProtectedFiles == true ? UnattendHiddenFiles.ShowAll
                    : UnattendHiddenFiles.ShowHidden,
                ShowEndTask = bar?.ShowEndTask == true,
                StartPins = start?.RemovePins == true ? UnattendPinMode.RemoveAll : UnattendPinMode.Default,
                DisableBingResults = profile.System.DisableBingResults == true,
                VisualEffects = effects?.Mode switch
                {
                    VisualEffectsMode.BestAppearance => UnattendVisualEffects.BestAppearance,
                    VisualEffectsMode.BestPerformance => UnattendVisualEffects.BestPerformance,
                    VisualEffectsMode.Custom => UnattendVisualEffects.Custom,
                    _ => UnattendVisualEffects.Default,
                },
                CustomEffects = Same(plan.Appearance.CustomEffects, effects?.Effects ?? []),
                CustomizeDesktopIcons = profile.Appearance.DesktopIcons is not null,
                DesktopIcons = Same(plan.Appearance.DesktopIcons, profile.Appearance.DesktopIcons ?? []),
                CustomizeStartFolders = start?.Folders is not null,
                StartFolders = Same(plan.Appearance.StartFolders, start?.Folders ?? []),
            },
            System = plan.System with
            {
                Tweaks = Toggled(
                    Toggled(plan.System.Tweaks, LongPathsTweak, profile.System.LongPaths == true),
                    PowerShellTweak, profile.System.PowerShellExecutionPolicy is not null),
                NumLock = ToPlan(keyboard?.NumLock),
                CapsLock = ToPlan(keyboard?.CapsLock),
                ScrollLock = ToPlan(keyboard?.ScrollLock),
                StickyKeys = keyboard?.StickyKeys?.Mode switch
                {
                    StickyKeysMode.Disabled => UnattendStickyKeys.Disabled,
                    StickyKeysMode.Custom => UnattendStickyKeys.Custom,
                    _ => UnattendStickyKeys.Default,
                },
                StickyKeyFlags = Same(plan.System.StickyKeyFlags, keyboard?.StickyKeys?.Flags ?? []),
            },
            AccountsAndNetwork = plan.AccountsAndNetwork with { DisableCoreIsolation = profile.System.DisableCoreIsolation == true },
        });
    }

    private static UnattendLockKey ToPlan(LockKeyState? state) => state switch
    {
        LockKeyState.On => UnattendLockKey.On,
        LockKeyState.Off => UnattendLockKey.Off,
        LockKeyState.Disabled => UnattendLockKey.Disabled,
        _ => UnattendLockKey.Default,
    };

    private static LockKeyState? FromPlan(UnattendLockKey key) => key switch
    {
        UnattendLockKey.On => LockKeyState.On,
        UnattendLockKey.Off => LockKeyState.Off,
        UnattendLockKey.Disabled => LockKeyState.Disabled,
        _ => null,
    };

    // A igualdade do plano compara a referência da lista: conteúdo igual mantém a mesma.
    private static IReadOnlyList<string> Same(IReadOnlyList<string> current, IReadOnlyList<string> next) =>
        current.SequenceEqual(next) ? current : [.. next];

    // Devolve a mesma lista quando nada muda: a igualdade do plano compara a referência.
    private static IReadOnlyList<string> Toggled(IReadOnlyList<string> list, string id, bool on) =>
        list.Contains(id) == on ? list : on ? [.. list, id] : [.. list.Where(x => x != id)];

    /// <summary>
    /// Predefinição ou XML importado: o que vier ligado passa para o perfil. O que vier no padrão não apaga a escolha
    /// que o perfil já tinha.
    /// </summary>
    private void AdoptFromPlan(UnattendPlan plan)
    {
        var profile = SelectedProfile.Profile;
        var look = plan.Appearance;
        var before = ProvisioningProfileSerializer.Serialize(profile);

        if (look.Theme != UnattendTheme.Default)
        {
            var theme = EnsureTheme();
            theme.AppsMode = theme.SystemMode = look.Theme == UnattendTheme.Dark ? ThemeMode.Dark : ThemeMode.Light;
        }

        if (look.LeftTaskbar || look.DisableWidgets || look.HideTaskViewButton || look.TaskbarSearch != UnattendSearchMode.Box)
        {
            var bar = profile.Appearance.Taskbar ??= new TaskbarSection();
            if (look.LeftTaskbar)
                bar.Alignment = TaskbarAlignment.Left;
            if (look.DisableWidgets)
                bar.ShowWidgets = false;
            if (look.HideTaskViewButton)
                bar.ShowTaskView = false;
            bar.Search = look.TaskbarSearch switch
            {
                UnattendSearchMode.Hide => TaskbarSearch.Hidden,
                UnattendSearchMode.Icon => TaskbarSearch.Icon,
                UnattendSearchMode.Label => TaskbarSearch.IconAndLabel,
                _ => bar.Search,
            };
        }

        if (look.ShowEndTask)
            (profile.Appearance.Taskbar ??= new TaskbarSection()).ShowEndTask = true;

        if (look.StartPins == UnattendPinMode.RemoveAll || look.CustomizeStartFolders)
        {
            var start = profile.Appearance.StartMenu ??= new StartMenuSection();
            if (look.StartPins == UnattendPinMode.RemoveAll)
                start.RemovePins = true;
            if (look.CustomizeStartFolders)
                start.Folders = [.. look.StartFolders];
        }

        if (look.CustomizeDesktopIcons)
            profile.Appearance.DesktopIcons = [.. look.DesktopIcons];
        if (look.VisualEffects != UnattendVisualEffects.Default)
        {
            profile.Appearance.VisualEffects = new()
            {
                Mode = look.VisualEffects switch
                {
                    UnattendVisualEffects.BestAppearance => VisualEffectsMode.BestAppearance,
                    UnattendVisualEffects.BestPerformance => VisualEffectsMode.BestPerformance,
                    _ => VisualEffectsMode.Custom,
                },
                Effects = look.VisualEffects == UnattendVisualEffects.Custom ? [.. look.CustomEffects] : null,
            };
        }

        if (look.DisableBingResults)
            profile.System.DisableBingResults = true;
        if (plan.AccountsAndNetwork.DisableCoreIsolation)
            profile.System.DisableCoreIsolation = true;
        var keys = plan.System;
        if (keys.NumLock != UnattendLockKey.Default || keys.CapsLock != UnattendLockKey.Default
            || keys.ScrollLock != UnattendLockKey.Default || keys.StickyKeys != UnattendStickyKeys.Default)
        {
            var keyboard = profile.System.Keyboard ??= new KeyboardSection();
            keyboard.NumLock = FromPlan(keys.NumLock) ?? keyboard.NumLock;
            keyboard.CapsLock = FromPlan(keys.CapsLock) ?? keyboard.CapsLock;
            keyboard.ScrollLock = FromPlan(keys.ScrollLock) ?? keyboard.ScrollLock;
            if (keys.StickyKeys != UnattendStickyKeys.Default)
            {
                keyboard.StickyKeys = keys.StickyKeys == UnattendStickyKeys.Disabled
                    ? new() { Mode = StickyKeysMode.Disabled }
                    : new() { Mode = StickyKeysMode.Custom, Flags = [.. keys.StickyKeyFlags] };
            }
        }

        if (look.ShowFileExtensions || look.LaunchToThisPc || look.HiddenFiles != UnattendHiddenFiles.HideHiddenAndSystem)
        {
            var explorer = profile.System.Explorer ??= new ExplorerSection();
            if (look.ShowFileExtensions)
                explorer.ShowFileExtensions = true;
            if (look.LaunchToThisPc)
                explorer.OpenExplorerToThisPc = true;
            if (look.HiddenFiles != UnattendHiddenFiles.HideHiddenAndSystem)
                explorer.ShowHiddenFiles = true;
            if (look.HiddenFiles == UnattendHiddenFiles.ShowAll)
                explorer.ShowProtectedFiles = true;
        }

        if (MachineSettingsApplier.IsComputerName(plan.General.ComputerName))
            profile.System.ComputerName = plan.General.ComputerName;
        if (plan.System.Tweaks.Contains(LongPathsTweak))
            profile.System.LongPaths = true;
        if (plan.System.Tweaks.Contains(PowerShellTweak))
            profile.System.PowerShellExecutionPolicy ??= PowerShellPolicy.RemoteSigned;

        if (ProvisioningProfileSerializer.Serialize(profile) != before)
            Persist();
        Show();
    }
}
