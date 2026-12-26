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
        // Um erro dentro de um evento da janela derruba o processo sem passar pelo catch abaixo.
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogFailure(e.ExceptionObject.ToString());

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
            LogFailure(ex.ToString());
            return 1;
        }

        return controller.ExitCode;
    }

    private static void LogFailure(string? details)
    {
        Console.Error.WriteLine($"A interface gráfica falhou: {details}");
        try
        {
            File.AppendAllText(@"X:\winprovision-ui-error.log", $"{DateTime.Now:O} {details}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Não foi possível gravar o log da interface: {ex.Message}");
        }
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
