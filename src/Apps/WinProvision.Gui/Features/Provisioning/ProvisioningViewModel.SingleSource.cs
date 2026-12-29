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
                    : plan.Appearance.HiddenFiles == UnattendHiddenFiles.ShowAll ? UnattendHiddenFiles.ShowAll
                    : UnattendHiddenFiles.ShowHidden,
            },
            System = plan.System with
            {
                Tweaks = Toggled(
                    Toggled(plan.System.Tweaks, LongPathsTweak, profile.System.LongPaths == true),
                    PowerShellTweak, profile.System.PowerShellExecutionPolicy is not null),
            },
        });
    }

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
            theme.AppsMode = look.Theme == UnattendTheme.Dark ? ThemeMode.Dark : ThemeMode.Light;
            var system = look.SystemTheme != UnattendTheme.Default ? look.SystemTheme : look.Theme;
            theme.SystemMode = system == UnattendTheme.Dark ? ThemeMode.Dark : ThemeMode.Light;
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

        if (look.ShowFileExtensions || look.LaunchToThisPc || look.HiddenFiles != UnattendHiddenFiles.HideHiddenAndSystem)
        {
            var explorer = profile.System.Explorer ??= new ExplorerSection();
            if (look.ShowFileExtensions)
                explorer.ShowFileExtensions = true;
            if (look.LaunchToThisPc)
                explorer.OpenExplorerToThisPc = true;
            if (look.HiddenFiles != UnattendHiddenFiles.HideHiddenAndSystem)
                explorer.ShowHiddenFiles = true;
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
