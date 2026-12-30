using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using WinProvision.Core.Ipc;
using WinProvision.Gui.Shell;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.Bundles;

public partial class CollectionProgressWindow : Window
{
    public CollectionProgressWindow() => AvaloniaXamlLoader.Load(this);

    /// <summary>
    /// Modo <c>--collection-progress &lt;pipe&gt;</c>: só esta janela, sem montar os serviços do aplicativo. É aberta pela CLI
    /// e não comanda nada; fechá-la não cancela a instalação.
    /// </summary>
    internal static CollectionProgressWindow Open(string pipeName)
    {
        Localizer.Initialize(DisplayLanguage(RenderingPolicy.DefaultSettingsPath()));
        var model = new CollectionProgressViewModel();
        var window = new CollectionProgressWindow { DataContext = model };
        window.Opened += (_, _) => _ = Task.Run(async () =>
        {
            try
            {
                await CollectionProgressChannel.ReadAsync(pipeName,
                    message => Dispatcher.UIThread.Post(() => model.Handle(message)), CancellationToken.None);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or JsonException)
            {
                // Sem canal não há o que mostrar: cai no aviso de interrupção.
            }

            Dispatcher.UIThread.Post(model.Disconnected);
        });
        return window;
    }

    private static string DisplayLanguage(string settingsPath)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(settingsPath));
            if (document.RootElement.TryGetProperty("displayLanguage", out var value) && value.GetString() is { Length: > 0 } language)
                return language;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // Primeiro logon: ainda não há preferências.
        }

        return Localizer.DefaultLocale;
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
