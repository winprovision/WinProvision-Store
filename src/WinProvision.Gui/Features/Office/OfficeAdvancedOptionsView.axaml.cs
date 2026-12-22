using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;

namespace WinProvision.Gui.Features.Office;

/// <summary>Modal "Opções avançadas do Office"; quem abre decide o que fazer com cada saída.</summary>
public partial class OfficeAdvancedOptionsView : UserControl
{
    public OfficeAdvancedOptionsView() => AvaloniaXamlLoader.Load(this);

    public event Action? Canceled;

    public event Action? Applied;

    /// <summary>Aplica as alterações e baixa os arquivos de instalação.</summary>
    public event Action? DownloadRequested;

    private OfficeViewModel? Model => DataContext as OfficeViewModel;

    private void OnRestore(object? sender, RoutedEventArgs e) => Model?.RestoreAdvancedDefaults();

    private void OnCancel(object? sender, RoutedEventArgs e) => Canceled?.Invoke();

    private void OnApply(object? sender, RoutedEventArgs e) => Applied?.Invoke();

    private void OnDownload(object? sender, RoutedEventArgs e) => DownloadRequested?.Invoke();

    private async void OnOpenFolder(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is { } top && Path.GetDirectoryName(Model?.OdtPath) is { Length: > 0 } folder)
            await top.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder));
    }
}
