using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace WinProvision.Gui.Features.AppModule;

/// <summary>Aba Programas. Diálogos e seletores são ligados pela <c>ProvisioningHubView</c>.</summary>
public sealed partial class AppPageView : UserControl
{
    /// <summary>A etiqueta guarda o ícone como objeto para o modelo não depender da interface gráfica.</summary>
    public static readonly FuncValueConverter<object?, IImage?> ChipImage = new(image => image as IImage);

    public AppPageView() => AvaloniaXamlLoader.Load(this);
}
