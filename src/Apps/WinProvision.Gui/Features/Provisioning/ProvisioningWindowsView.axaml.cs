using Avalonia.Controls;
using Avalonia.Threading;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Aba Windows: a instalação do Windows.</summary>
public sealed partial class ProvisioningWindowsView : UserControl
{
    public ProvisioningWindowsView()
    {
        InitializeComponent();
        // Impede que o foco inicial de controles internos deixe o primeiro cartão rolado sob a barra de abas.
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => AnswerScroll.Offset = default, DispatcherPriority.Loaded);
    }
}
