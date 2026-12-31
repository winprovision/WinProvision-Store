using System.Runtime.InteropServices;

namespace WinProvision.Gui.Features.Setup;

/// <summary>
/// Põe a tela de preparação na frente quando ela é aberta por uma tarefa agendada, sem o direito de primeiro plano: a
/// barra de tarefas fica por cima e, no primeiro logon do Windows 11, o menu Iniciar abre sobre a tela. O shell só
/// rebaixa a barra para a janela em tela cheia ativa.
/// </summary>
public static partial class SetupScreenTaskbar
{
    /// <summary>Só no começo: depois disso a tela não toma o foco de ninguém.</summary>
    private static readonly TimeSpan ActivationWindow = TimeSpan.FromMinutes(1);

    /// <summary>Os processos do shell que ficam por cima da tela: a barra, o Iniciar e a pesquisa.</summary>
    private static readonly string[] ShellProcesses =
        ["explorer", "StartMenuExperienceHost", "SearchHost", "SearchApp", "ShellExperienceHost"];

    /// <summary>
    /// Só toma o primeiro plano do shell (ou de ninguém), nunca de um instalador ou do Bloco de Notas. Minimizada ou depois
    /// de ceder a vez ("Ver log"), a tela não volta sozinha.
    /// </summary>
    public static bool ShouldActivate(bool minimized, bool yielded, nint window, nint foreground, string? foregroundProcess,
        TimeSpan sinceOpened) =>
        !minimized && !yielded && window != 0 && foreground != window && sinceOpened < ActivationWindow
        && (foreground == 0 || ShellProcesses.Contains(foregroundProcess, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Só sobe a janela se é a própria barra que está por cima, e não sobre um diálogo de sempre visível que tem o foco
    /// (o de um instalador ficaria escondido). Minimizada ou depois de ceder a vez ("Ver log"), não mexe.
    /// </summary>
    public static bool ShouldRaise(bool minimized, bool yielded, nint window, nint taskbar, nint onTaskbarArea,
        nint foreground, bool foregroundIsTopmost) =>
        !minimized && !yielded && window != 0 && taskbar != 0 && onTaskbarArea == taskbar
        && (foreground == taskbar || !foregroundIsTopmost);

    /// <summary>
    /// Uma conferência: no começo, tenta o primeiro plano; sem ele, para o piscar do botão e, se a barra está por cima,
    /// sobe a janela na faixa de sempre visível sem ativá-la.
    /// </summary>
    internal static void Keep(nint window, bool minimized, bool yielded, TimeSpan sinceOpened)
    {
        var foreground = GetForegroundWindow();
        if (window == 0 || minimized || yielded || foreground == window)
            return;

        if (ShouldActivate(minimized, yielded, window, foreground, ProcessNameOf(foreground), sinceOpened))
        {
            // O Windows dá o primeiro plano a quem enviou a última entrada: uma entrada de mouse vazia, sem efeito na
            // tela, como o PowerToys faz. O menu Iniciar fecha quando perde o foco.
            var input = default(Input);
            _ = SendInput(1, in input, Marshal.SizeOf<Input>());
            _ = SetForegroundWindow(window);
            foreground = GetForegroundWindow();
            if (foreground == window)
                return;
        }

        var flash = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = window, Flags = FlashStop };
        _ = FlashWindowEx(in flash);

        // Só a barra do monitor principal, e só se a tela está no mesmo monitor.
        var taskbar = FindWindow("Shell_TrayWnd", null);
        if (taskbar == 0 || !GetWindowRect(taskbar, out var bar) || !GetWindowRect(window, out var screen))
            return;

        var center = new Point { X = bar.Left + ((bar.Right - bar.Left) / 2), Y = bar.Top + ((bar.Bottom - bar.Top) / 2) };
        if (center.X < screen.Left || center.X >= screen.Right || center.Y < screen.Top || center.Y >= screen.Bottom)
            return;

        var hit = WindowFromPoint(center);
        var root = hit == 0 ? 0 : GetAncestor(hit, RootAncestor);
        var topmost = foreground != 0 && (GetWindowLongPtr(foreground, ExtendedStyle) & TopMostStyle) != 0;
        if (ShouldRaise(minimized, yielded, window, taskbar, root, foreground, topmost))
            _ = SetWindowPos(window, TopMost, 0, 0, 0, 0, NoSize | NoMove | NoActivate);
    }

    private static string? ProcessNameOf(nint window)
    {
        if (window == 0 || GetWindowThreadProcessId(window, out var id) == 0)
            return null;

        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)id);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private const uint FlashStop = 0;
    private const uint RootAncestor = 2;
    private const nint TopMost = -1;
    private const uint NoSize = 0x0001;
    private const uint NoMove = 0x0002;
    private const uint NoActivate = 0x0010;
    private const int ExtendedStyle = -20;
    private const nint TopMostStyle = 0x0008;

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    /// <summary><c>INPUT</c> de mouse; zerado, não move nem clica.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X;
        public int Y;
        public uint Data;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public nint Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindow(string className, string? windowName);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint window, int index);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FlashWindowEx(in FlashInfo info);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    [LibraryImport("user32.dll")]
    private static partial uint SendInput(uint count, in Input inputs, int size);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint window, out Rect rect);

    [LibraryImport("user32.dll")]
    private static partial nint WindowFromPoint(Point point);

    [LibraryImport("user32.dll")]
    private static partial nint GetAncestor(nint window, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
}
