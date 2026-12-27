using Avalonia.Controls;
using Avalonia.Interactivity;

namespace WinProvision.PeUi.Views;

public partial class ProgressPage : UserControl
{
    public ProgressPage()
    {
        InitializeComponent();
    }

    // Acompanha as linhas novas; rolar para cima não é desfeito até chegar outra.
    private void OnLogScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentDelta.Y > 0 && sender is ScrollViewer viewer)
            viewer.ScrollToEnd();
    }

    private void OnToggleLogClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ProgressPageViewModel vm)
        {
            vm.IsLogExpanded = !vm.IsLogExpanded;
        }
    }
}
