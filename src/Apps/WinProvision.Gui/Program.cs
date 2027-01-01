// Entrada inspirada em UniGetUI.Avalonia.Program — Copyright (c) 2025 Martí Climent — MIT License.
// Reescrita mínima (sem CLI/TUI/IPC do UniGetUI). Ver THIRD-PARTY-NOTICES.md (BLOCO-31).
using System.Runtime.InteropServices;
using Avalonia;
using WinProvision.Core.Ipc;
using WinProvision.Core.Diagnostics;
using WinProvision.Gui.Shared.Models;
using WinProvision.Gui.Shell;

namespace WinProvision.Gui;

internal static partial class Program
{
    /// <summary>Instância única, ativa só no modo segundo plano; vive até o processo terminar.</summary>
    internal static SingleInstance? Instance { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        // Janela ou tela de andamento do collection apply: processo à parte, antes da instância única e dos links.
        if (args is [CollectionProgressChannel.Argument or CollectionProgressChannel.SetupArgument, _])
        {
            RegisterGlobalExceptionHandlers();
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }

        // Link winprovision:// (BLOCO-428): com o aplicativo já aberto, ele mostra o pacote e esta execução termina.
        if (PackageLink.FindIn(args) is { } link && HandOver(link))
            return 0;

        // BLOCO-113: com o modo ligado, uma segunda abertura só traz a janela da instância que está na bandeja.
        if (BackgroundMode.ReadBool(RenderingPolicy.DefaultSettingsPath(), "interface", "keepRunningInBackground", false))
        {
            var instance = new SingleInstance();
            if (!instance.TryAcquire())
            {
                instance.Dispose();
                return 0;
            }

            Instance = instance;
        }

        RegisterGlobalExceptionHandlers();

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    private static bool HandOver(string link)
    {
        // Só o processo que o usuário acabou de abrir pode passar o primeiro plano à janela já existente.
        _ = AllowSetForegroundWindow(AnyProcess);
        return AppChannel.SendAsync(AppChannel.Open, link, AppChannel.DefaultPipeName, CancellationToken.None)
            .GetAwaiter().GetResult() is { Ok: true };
    }

    private const uint AnyProcess = uint.MaxValue;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint processId);

    private static void RegisterGlobalExceptionHandlers()
    {
        var version = typeof(Program).Assembly.GetName().Version?.ToString(3);

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is not Exception ex)
                return;

            try
            {
                CrashReportWriter.TryWrite(CrashReportWriter.DefaultLogsDirectory, ex, "AppDomain", version);
                AppLog.Error(ex, "crash");
            }
            catch
            {
                // Nunca mascarar o crash original.
            }
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            try
            {
                AppLog.Error(LogSanitizer.Sanitize($"Unobserved task exception: {e.Exception}"), "crash");
                CrashReportWriter.TryWrite(CrashReportWriter.DefaultLogsDirectory, e.Exception, "TaskScheduler", version);
                e.SetObserved();
            }
            catch
            {
                // Nunca mascarar a exceção original.
            }
        };
    }

    // Configuração do Avalonia, também usada pelo designer visual.
    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();

        // BLOCO-112: sem GPU de hardware o desenho por software evita uma janela lenta ou em branco.
        if (OperatingSystem.IsWindows() && RenderingPolicy.ShouldUseSoftwareRendering())
            builder = builder.With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] });

        return builder;
    }
}
