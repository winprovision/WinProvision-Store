using Avalonia.Controls;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Aba Configurações achatada (sem sub-wizard interno). Diálogos e seletores são ligados pela <see cref="ProvisioningHubView"/>.</summary>
public sealed partial class ProvisioningPageView : UserControl
{
    public ProvisioningPageView()
    {
        InitializeComponent();
    }
}
