using CommunityToolkit.Mvvm.Input;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Um dos cards do resumo; o clique leva à etapa que o edita.</summary>
public sealed record ReviewCard(string Icon, string Title, string Summary, string Badge, IRelayCommand Go);

/// <summary>BLOCO-355/671: o resumo da etapa Revisar e aplicar. A instalação é resumida em Gerar mídia.</summary>
public sealed partial class ProvisioningViewModel
{
    public IReadOnlyList<ReviewCard> ReviewCards
    {
        get
        {
            var changes = Changes;
            ReviewCard Card(int step, string icon, string title, int count, IEnumerable<string?> parts)
            {
                var names = string.Join(", ", parts.Where(part => !string.IsNullOrEmpty(part)));
                return new(icon, title, names.Length > 0 ? names : Localizer.T("No changes"), ChangeText.Of(count),
                    new RelayCommand(() => GoToStep(step)));
            }

            var system = SelectedProfile.Profile.System;
            var appearance = SelectedProfile.Profile.Appearance;
            var apps = system.RemovedApps?.Count ?? 0;
            return
            [
                Card(SystemStep, "icon:status.shield", Localizer.T("System and Privacy"), changes.System,
                [
                    system.LongPaths == true ? Localizer.T("Long paths") : null,
                    system.PowerShellExecutionPolicy is null ? null : "PowerShell",
                    system.PowerPlan is null ? null : Localizer.T("Power plan"),
                    system.Dns is null ? null : "DNS",
                    changes.Computer > 0 ? Localizer.T("Computer") : null,
                    system.ComputerName is { } name ? $"{Localizer.T("Computer name")}: {name}" : null,
                    system.Tweaks?.Count > 0 ? Localizer.T("Windows tweaks") : null,
                    apps > 0 ? string.Format(Localizer.T("{0} bloatwares"), apps) : null,
                    changes.SystemAdvanced > 0 ? Localizer.T("Advanced options") : null,
                ]),
                Card(PersonalizationStep, "icon:object.appearance", Localizer.T("Personalization"), changes.Personalization,
                [
                    changes.Theme > 0 ? Localizer.T("Theme") : null,
                    changes.Wallpaper > 0 ? Localizer.T("Wallpaper") : null,
                    appearance.Taskbar is null ? null : Localizer.T("Taskbar"),
                    ChangesLockScreen(appearance) ? Localizer.T("Lock screen") : null,
                    changes.Explorer > 0 ? Localizer.T("File Explorer") : null,
                    ChangesStartMenu(appearance) ? Localizer.T("Start menu") : null,
                    appearance.DesktopIcons is null ? null : Localizer.T("Desktop icons"),
                    appearance.VisualEffects is null ? null : Localizer.T("Visual effects"),
                    system.DisableBingResults == true ? "Bing" : null,
                ]),
            ];
        }
    }

    /// <summary>Erros e avisos do <c>autounattend.xml</c> que vale resolver antes de gerar a mídia.</summary>
    public string ReviewAlerts => string.Join(Environment.NewLine,
        Unattend.Problems.Concat(Unattend.Warnings).Select(problem => problem.Text));

    public bool HasReviewAlerts => Unattend.Problems.Count + Unattend.Warnings.Count > 0;
}
