using Avalonia.Controls;
using Avalonia.Interactivity;

namespace WinProvision.PeUi.Views;

public partial class CountdownPage : UserControl
{
    public CountdownPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        CancelButton.Focus();
    }
}
