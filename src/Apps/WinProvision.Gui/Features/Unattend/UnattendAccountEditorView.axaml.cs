using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace WinProvision.Gui.Features.Unattend;

public sealed partial class UnattendAccountEditorView : UserControl
{
    public UnattendAccountEditorView() => InitializeComponent();

    public event Action<bool>? Closed;

    private void OnCancel(object? sender, RoutedEventArgs e) => Closed?.Invoke(false);

    private void OnSave(object? sender, RoutedEventArgs e) => Closed?.Invoke(true);
}
