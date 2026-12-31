using Avalonia.Controls;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Aba Configurações: mostra a etapa escolhida. Diálogos e seletores são ligados pela <see cref="ProvisioningHubView"/>.</summary>
public sealed partial class ProvisioningPageView : UserControl
{
    public ProvisioningPageView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not ProvisioningViewModel model)
                return;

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
            ProvisioningViewModel.SystemStep => new ProvisioningGeneralView(),
            ProvisioningViewModel.PersonalizationStep => new ProvisioningAppearanceView(),
            _ => new ProvisioningApplyView(),
        };
    }
}
