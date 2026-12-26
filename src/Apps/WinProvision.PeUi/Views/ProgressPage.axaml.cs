using Avalonia.Controls;
using Avalonia.Interactivity;

namespace WinProvision.PeUi.Views;

public partial class ProgressPage : UserControl
{
    public ProgressPage()
    {
        InitializeComponent();
    }

    private void OnToggleLogClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ProgressPageViewModel vm)
        {
            vm.IsLogExpanded = !vm.IsLogExpanded;
        }
    }
}
