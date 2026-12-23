using Avalonia.Controls;
using Avalonia.Interactivity;

namespace WinProvision.Gui.Features.Provisioning;

public sealed partial class OfficeDialogView : UserControl
{
    public OfficeDialogView() => InitializeComponent();

    public event Action<bool>? Closed;

    private void OnCancel(object? sender, RoutedEventArgs e) => Closed?.Invoke(false);

    private void OnSave(object? sender, RoutedEventArgs e) => Closed?.Invoke(true);
}
