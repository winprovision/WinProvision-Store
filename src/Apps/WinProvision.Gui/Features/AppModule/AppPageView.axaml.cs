using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace WinProvision.Gui.Features.AppModule;

/// <summary>Aba Programas. Diálogos e seletores são ligados pela <c>ProvisioningHubView</c>.</summary>
public sealed partial class AppPageView : UserControl
{
    public AppPageView() => AvaloniaXamlLoader.Load(this);
}
