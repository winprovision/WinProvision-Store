using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace WinProvision.Gui.Features.Office;

/// <summary>Prévia somente leitura do <c>configuration.xml</c>.</summary>
public partial class OfficeXmlPreviewView : UserControl
{
    public OfficeXmlPreviewView() => AvaloniaXamlLoader.Load(this);

    public event Action? Closed;

    private void OnClose(object? sender, RoutedEventArgs e) => Closed?.Invoke();

    private async void OnCopy(object? sender, RoutedEventArgs e)
    {
        if (DataContext is OfficeViewModel model && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(model.ConfigurationXml);
            model.StatusMessage = model.CopiedXmlMessage;
        }
    }
}
