using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using WinProvision.Contracts.WinPe;

namespace WinProvision.PeUi;

internal static class Program
{
    /// <summary>
    /// Criado quando o agente começa a rodar. O startnet.cmd só recorre ao agente de texto se a
    /// interface falhar sem este arquivo, para nunca executar uma instalação duas vezes.
    /// </summary>
    internal const string StartedMarker = @"X:\winprovision-ui.started";

    [STAThread]
    public static int Main(string[] args)
    {
        var dryRun = args.Contains("--dry-run");
        var controller = new PeUiController(new WinPeAgentOptions(DryRun: dryRun));
        App.ShellFactory = () => controller.Shell;

        try
        {
            AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .WithInterFont()
                .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] })
                .StartWithClassicDesktopLifetime([], lifetime => lifetime.Startup += (_, _) => Attach(lifetime, controller));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"A interface gráfica falhou: {ex.Message}");
            return 1;
        }

        return controller.ExitCode;
    }

    private static void Attach(IClassicDesktopStyleApplicationLifetime lifetime, PeUiController controller)
    {
        if (lifetime.MainWindow is not { } window)
            return;

        controller.CloseRequested += window.Close;
        // Fechar a janela no meio de uma instalação deixaria o disco pela metade.
        window.Closing += (_, e) => e.Cancel = controller.IsBusy;
        window.Opened += (_, _) => controller.Start();
    }
}
