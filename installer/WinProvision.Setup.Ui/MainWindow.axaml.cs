using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace WinProvision.Setup.Ui;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Closing += OnWindowClosing;
        Opened += (_, _) => ShowSystemBackdrop();
    }

    // O fundo opaco do XAML é o reserva; com Mica ou acrílico disponível ele precisa sair da frente.
    private void ShowSystemBackdrop()
    {
        if (ActualTransparencyLevel != WindowTransparencyLevel.None)
        {
            Background = Brushes.Transparent;
        }
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (DataContext is SetupViewModel vm && vm.IsApplying && !vm.CanCancel)
        {
            // Cancelamento já em andamento: aguarda o Burn concluir o rollback antes de encerrar.
            e.Cancel = true;
            return;
        }

        if (DataContext is SetupViewModel applyingVm && applyingVm.IsApplying && applyingVm.CanCancel)
        {
            e.Cancel = true;
            applyingVm.CancelCommand.Execute(null);
        }
    }

    public async Task<string?> PickInstallFolderAsync(string currentFolder)
    {
        IStorageFolder? startLocation = null;
        if (!string.IsNullOrWhiteSpace(currentFolder) && Directory.Exists(currentFolder))
        {
            startLocation = await StorageProvider.TryGetFolderFromPathAsync(currentFolder);
        }

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = (DataContext as SetupViewModel)?.Text.FolderPickerTitle,
            AllowMultiple = false,
            SuggestedStartLocation = startLocation
        });

        var selected = folders.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(selected))
        {
            return null;
        }

        // Se o usuário escolheu uma pasta genérica (ex.: D:\Apps), garante a subpasta do produto.
        var trimmed = selected.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var leaf = Path.GetFileName(trimmed);
        return leaf.Equals("WinProvision Store", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : Path.Combine(trimmed, "WinProvision Store");
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(e);
        }
    }

    private void OnMinimizeClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;
}
