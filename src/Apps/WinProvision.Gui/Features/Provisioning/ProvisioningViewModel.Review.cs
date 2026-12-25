using CommunityToolkit.Mvvm.Input;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Office;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Um dos cinco cards do resumo; o clique leva à etapa que o edita.</summary>
public sealed record ReviewCard(string Icon, string Title, string Summary, bool IsOk, IRelayCommand Go)
{
    public string Glyph => IsOk ? "✓" : "○";

    public string Color => IsOk ? "#3E9B54" : "#C9871F";
}

/// <summary>BLOCO-355: o resumo da etapa Revisar e aplicar.</summary>
public sealed partial class ProvisioningViewModel
{
    public IReadOnlyList<ReviewCard> ReviewCards
    {
        get
        {
            var ready = Readiness;
            ReviewCard Card(int item, int step, string icon, string title, params string?[] parts) => new(
                icon, title, string.Join(" · ", parts.Where(part => !string.IsNullOrEmpty(part))), ready[item].IsOk,
                new RelayCommand(() => GoToStep(step)));

            return
            [
                InstallationCard(),
                DiskCard(),
                SystemCard(),
                PersonalizationCard(),
                SoftwareCard(),
            ];

            ReviewCard InstallationCard()
            {
                var plan = Unattend.Plan;
                var accounts = plan.AccountsAndNetwork.Accounts;
                return Card(0, InstallStep, "icon:action.settings", Localizer.T("Installation (autounattend.xml)"),
                    Unattend.Edition?.Label, Unattend.Architecture?.Label, plan.General.DisplayLanguage.ToUpperInvariant(),
                    accounts.Count > 0 ? accounts[0].Name : Unattend.AccountMode?.Label);
            }

            ReviewCard DiskCard() => !Unattend.HasPartitionOptions
                ? Card(1, DiskStep, "icon:hardware.storage", Localizer.T("Disk and WinPE"), Unattend.PeMode?.Label)
                : Card(1, DiskStep, "icon:hardware.storage", Localizer.T("Disk and WinPE"),
                    Unattend.Layout?.Label,
                    Unattend.UsesFixedDisk
                        ? string.Format(Localizer.T("Disk {0}"), Unattend.Plan.DiskAndPe.DiskIndex)
                        : Localizer.T("Ask which disk"),
                    Unattend.ShowsEmptyDiskGuard && Unattend.RequireEmptyDisk ? Localizer.T("Empty disk only") : null);

            ReviewCard SystemCard() => Card(2, SystemStep, "icon:status.shield", Localizer.T("System and Privacy"),
                string.Format(Localizer.T("{0} bloatwares"), Unattend.Plan.AppsAndScripts.RemovedApps.Count),
                Unattend.PreventDeviceEncryption ? Localizer.T("BitLocker blocked") : null,
                SelectedProfile.Profile.System.LongPaths == true ? "Long Paths" : null);

            ReviewCard PersonalizationCard()
            {
                var appearance = SelectedProfile.Profile.Appearance;
                var parts = new[]
                {
                    appearance.Theme is null ? null : Localizer.T("Theme"),
                    appearance.Wallpaper is null ? null : Localizer.T("Wallpaper"),
                    appearance.Taskbar is null ? null : Localizer.T("Taskbar"),
                };
                return Card(3, PersonalizationStep, "icon:object.appearance", Localizer.T("Personalization"),
                    parts.All(part => part is null) ? [Localizer.T("No changes")] : parts);
            }

            ReviewCard SoftwareCard()
            {
                var software = SelectedProfile.Profile.Software;
                var office = software.Office is not { } section ? null
                    : OfficeCatalog.Products.FirstOrDefault(p => string.Equals(p.ProductId, section.ProductId, StringComparison.OrdinalIgnoreCase))?.DisplayName
                        ?? "Microsoft Office";
                return Card(4, SoftwareStep, "icon:object.package", Localizer.T("Software and Office"),
                    string.Format(Localizer.T("{0} WinGet apps"), software.Packages.Count), office);
            }
        }
    }

    /// <summary>Erros e avisos do <c>autounattend.xml</c> que vale resolver antes de gerar a mídia.</summary>
    public string ReviewAlerts => string.Join(Environment.NewLine,
        Unattend.Problems.Concat(Unattend.Warnings).Select(problem => problem.Text));

    public bool HasReviewAlerts => Unattend.Problems.Count + Unattend.Warnings.Count > 0;
}
