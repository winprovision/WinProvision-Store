using Avalonia.Controls;
using Avalonia.Interactivity;

namespace WinProvision.Gui.Features.Unattend;

public sealed partial class UnattendAccountsDialogView : UserControl
{
    public UnattendAccountsDialogView() => InitializeComponent();

    public event Action? Closed;

    private void OnDone(object? sender, RoutedEventArgs e) => Closed?.Invoke();
}
