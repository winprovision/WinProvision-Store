using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using WinProvision.Contracts.Provisioning;
using WinProvision.Core.Ipc;
using WinProvision.Core.Process;
using WinProvision.Platform.Icons;
using WinProvision.Platform.Localization;
using Process = System.Diagnostics.Process;

namespace WinProvision.Gui.Features.Setup;

/// <summary>
/// Modo <c>--setup-screen &lt;pipe&gt;</c>: tela cheia do primeiro logon e da retomada, sem montar os serviços do
/// aplicativo. É aberta pela CLI; minimizar ou fechar não cancela a instalação.
/// </summary>
internal sealed partial class SetupScreenWindow : Window
{
    private const string ReplaceSignal = @"Local\WinProvision.SetupScreen";

    private readonly SetupScreenViewModel _model;
    private readonly DispatcherTimer _taskbar = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Stopwatch _sinceOpened = new();
    private IDisposable? _replace;
    private int _run;
    private bool _leaving;

    private SetupScreenWindow(SetupScreenViewModel model)
    {
        _model = model;
        DataContext = model;
        Content = new SetupScreenView { DataContext = model };
        Title = "WinProvision Store";
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://WinProvision.Gui/Assets/winprovision.ico")));
        RequestedThemeVariant = ThemeVariant.Dark;
        WindowState = WindowState.FullScreen;
        Topmost = true;

        // Restaurada da barra de tarefas, volta à tela cheia e à frente.
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty && WindowState is WindowState.Normal or WindowState.Maximized)
                WindowState = WindowState.FullScreen;
        };
        Activated += (_, _) => Topmost = true;

        // Sem o primeiro plano a barra de tarefas e o menu Iniciar ficam por cima: ver SetupScreenTaskbar.
        _taskbar.Tick += (_, _) => SetupScreenTaskbar.Keep(TryGetPlatformHandle()?.Handle ?? 0,
            WindowState == WindowState.Minimized, yielded: !Topmost, _sinceOpened.Elapsed);

        model.CloseRequested = Close;
        model.MinimizeRequested = () => WindowState = WindowState.Minimized;
        model.RestartRequested = () => _ = LeaveAsync("/r", "/t", "0");
        model.SignOutRequested = () => _ = LeaveAsync("/l");
        model.LogRequested = OpenLog;
        model.RetryRequested = Retry;
    }

    internal static SetupScreenWindow Open(string pipeName)
    {
        // "Idioma do Windows": no primeiro logon ainda não há preferência salva.
        Localizer.Initialize((GetUserDefaultUILanguage() & 0x3ff) == 0x16 ? "pt-BR" : "en");
        var model = new SetupScreenViewModel
        {
            SystemText = $"Windows {(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? 11 : 10)} · "
                + RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(),
            IconLoader = CreateIconLoader(),
        };
        var window = new SetupScreenWindow(model);
        window.Opened += (_, _) =>
        {
            window.ReplaceOlderScreen();
            window.Listen(pipeName, connectTimeout: null, CancellationToken.None);
            window._sinceOpened.Start();
            window._taskbar.Start();
        };
        window.Closed += (_, _) =>
        {
            window._taskbar.Stop();
            window._replace?.Dispose();
        };
        return window;
    }

    private void Listen(string pipeName, TimeSpan? connectTimeout, CancellationToken cancellationToken)
    {
        var run = _run;
        _ = Task.Run(async () =>
        {
            try
            {
                await CollectionProgressChannel.ReadAsync(pipeName, message => Dispatcher.UIThread.Post(() =>
                {
                    if (run == _run)
                        _model.Handle(message);
                }), cancellationToken, connectTimeout);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or JsonException
                or OperationCanceledException)
            {
                // Sem canal não há o que mostrar: cai no aviso de interrupção.
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (run == _run)
                    _model.Disconnected();
            });
        }, CancellationToken.None);
    }

    /// <summary>
    /// Repete o <c>collection apply</c> com a mesma permissão desta tela. Sem redirecionar a saída e sem o
    /// <c>ProcessRunner</c>: fechar a tela não pode encerrar nem quebrar a instalação.
    /// </summary>
    private void Retry(IReadOnlyList<string> arguments)
    {
        var pipeName = CollectionProgressChannel.NewPipeName();
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "winprovision.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments.Append("--progress-pipe").Append(pipeName))
            start.ArgumentList.Add(argument);

        try
        {
            var process = Process.Start(start);
            if (process is null)
                return;

            _run++;
            _model.BeginRetry();
            // A CLI confere os arquivos antes de criar o canal; se ela sair sem criar, a espera termina.
            Listen(pipeName, TimeSpan.FromMinutes(30), SetupScreenSystem.CancelAfterExit(process, TimeSpan.FromSeconds(5)));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            // Fica o resumo, com o botão.
        }
    }

    /// <summary>A retomada abre outra tela quando a rede conecta: a antiga fecha.</summary>
    private void ReplaceOlderScreen()
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            var others = Process.GetProcessesByName(current.ProcessName).Select(process =>
            {
                using (process)
                    return process.Id;
            }).ToList();
            _replace = SetupScreenSystem.ReplaceOlderScreens(ReplaceSignal, current.Id, others, () => Dispatcher.UIThread.Post(Close));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or WaitHandleCannotBeOpenedException)
        {
            // Sem o sinal ficam duas telas; nada deixa de funcionar.
        }
    }

    private void OpenLog(string path)
    {
        if (!File.Exists(path))
            return;

        Topmost = false;
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe")) { UseShellExecute = false };
        start.ArgumentList.Add(path);
        try
        {
            using var process = Process.Start(start);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            Topmost = true;
        }
    }

    private async Task LeaveAsync(params string[] arguments)
    {
        if (_leaving)
            return;

        _leaving = true;
        // Sair no meio do script deixaria para trás a tarefa que abre o aplicativo, e os comandos seguintes do arquivo de
        // resposta (os do usuário e a limpeza) não rodariam.
        var pending = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Setup", "Scripts",
            ProvisioningMediaLayout.FirstRunPendingName);
        await SetupScreenSystem.WaitForScriptAsync(ProvisioningMediaLayout.FirstRunRunningName, pending, TimeSpan.FromMinutes(5));
        await new ProcessRunner().RunAsync(new ProcessRunOptions(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), arguments));
        _leaving = false;
    }

    private static Func<SetupItem, Task<Bitmap?>> CreateIconLoader()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinProvision");
        var repository = new Lazy<PackageIconRepository>(() => new PackageIconRepository(
            new BoundedIconCache(Path.Combine(root, "icons")), Path.Combine(root, "Cache", "icon-index-v3.json")));
        return item => Task.Run(async () =>
        {
            var file = await repository.Value.GetPathAsync(item.ProviderId, item.PackageId, null, item.Name);
            if (file is null)
                return null;

            try
            {
                using var stream = File.OpenRead(file);
                return Bitmap.DecodeToWidth(stream, 64, BitmapInterpolationMode.HighQuality);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
                or NullReferenceException)
            {
                return null;
            }
        });
    }

    [LibraryImport("kernel32.dll")]
    private static partial ushort GetUserDefaultUILanguage();
}
