using Avalonia.Controls;
using Avalonia.Interactivity;

namespace WinProvision.Gui.Features.Unattend;

public sealed partial class BloatwareDialogView : UserControl
{
    public BloatwareDialogView() => InitializeComponent();

    public event Action<bool>? Closed;

    private void OnCancel(object? sender, RoutedEventArgs e) => Closed?.Invoke(false);

    private void OnApply(object? sender, RoutedEventArgs e) => Closed?.Invoke(true);
}
