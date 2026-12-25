using System.Runtime.InteropServices;

namespace WinProvision.Cli.Output;

/// <summary>Símbolos usados na saída humana, com alternativa ASCII quando o terminal não suporta Unicode.</summary>
public sealed record CliSymbols(
    string Success,
    string Failure,
    string Warning,
    string BarFilled,
    string BarEmpty,
    string Arrow,
    IReadOnlyList<string> Spinner)
{
    public static CliSymbols Unicode { get; } = new("✓", "✗", "!", "█", "░", "→",
        ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"]);

    public static CliSymbols Ascii { get; } = new("OK", "X", "!", "#", "-", "->",
        ["|", "/", "-", "\\"]);
}

/// <summary>Capacidades detectadas para um único fluxo de saída (stdout ou stderr).</summary>
public sealed record StreamCapabilities(bool Interactive, bool Color, bool Unicode, int Width)
{
    public static StreamCapabilities Plain { get; } = new(Interactive: false, Color: false, Unicode: false, Width: 80);

    public CliSymbols Symbols => Unicode ? CliSymbols.Unicode : CliSymbols.Ascii;
}

/// <summary>Capacidades do terminal para stdout e stderr, separadas para não misturar redirecionamentos.</summary>
public sealed partial record TerminalCapabilities(StreamCapabilities Stdout, StreamCapabilities Stderr)
{
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;
    private const uint EnableProcessedOutput = 0x0001;
    private const uint EnableVirtualTerminalProcessing = 0x0004;
    private const nint InvalidHandleValue = -1;

    public static TerminalCapabilities Plain { get; } = new(StreamCapabilities.Plain, StreamCapabilities.Plain);

    public bool CanAnimate => Stderr.Interactive;

    /// <summary>
    /// Monta as capacidades a partir de sinais já avaliados. Usado por <see cref="Detect"/> e pelos testes.
    /// </summary>
    public static TerminalCapabilities From(
        bool stdoutRedirected,
        bool stderrRedirected,
        string? noColor,
        bool vtEnabledOut,
        bool vtEnabledErr,
        bool unicode,
        int width)
    {
        var colorBlocked = !string.IsNullOrEmpty(noColor);
        var normalizedWidth = width > 0 ? width : 80;
        var stdoutInteractive = !stdoutRedirected;
        var stderrInteractive = !stderrRedirected;

        var stdout = new StreamCapabilities(
            Interactive: stdoutInteractive,
            Color: stdoutInteractive && !colorBlocked && vtEnabledOut,
            Unicode: stdoutInteractive && unicode,
            Width: normalizedWidth);

        var stderr = new StreamCapabilities(
            Interactive: stderrInteractive,
            Color: stderrInteractive && !colorBlocked && vtEnabledErr,
            Unicode: stderrInteractive && unicode,
            Width: normalizedWidth);

        return new TerminalCapabilities(stdout, stderr);
    }

    /// <summary>Detecta redirecionamento, <c>NO_COLOR</c>, VT/ANSI (Windows 10 1809+), Unicode e largura.</summary>
    public static TerminalCapabilities Detect()
    {
        var stdoutRedirected = Console.IsOutputRedirected;
        var stderrRedirected = Console.IsErrorRedirected;
        var noColor = Environment.GetEnvironmentVariable("NO_COLOR");

        var vtOut = !stdoutRedirected && TryEnableVirtualTerminal(StdOutputHandle);
        var vtErr = !stderrRedirected && TryEnableVirtualTerminal(StdErrorHandle);
        var unicode = (!stdoutRedirected || !stderrRedirected) && DetectUnicodeSupport();
        var width = ReadWindowWidth();

        return From(stdoutRedirected, stderrRedirected, noColor, vtOut, vtErr, unicode, width);
    }

    private static bool DetectUnicodeSupport()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WT_SESSION")))
            return true;

        if (string.Equals(Environment.GetEnvironmentVariable("TERM_PROGRAM"), "vscode", StringComparison.OrdinalIgnoreCase))
            return true;

        try
        {
            return Console.OutputEncoding.CodePage == 65001;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static int ReadWindowWidth()
    {
        try
        {
            var width = Console.WindowWidth;
            return width > 0 ? width : 80;
        }
        catch (IOException)
        {
            return 80;
        }
    }

    // Documentação oficial Microsoft: GetStdHandle + GetConsoleMode + SetConsoleMode
    // com ENABLE_VIRTUAL_TERMINAL_PROCESSING (0x0004) e ENABLE_PROCESSED_OUTPUT (0x0001).
    private static bool TryEnableVirtualTerminal(int stdHandleId)
    {
        if (!OperatingSystem.IsWindows())
            return true;

        var handle = GetStdHandle(stdHandleId);
        if (handle == nint.Zero || handle == InvalidHandleValue)
            return false;

        if (!GetConsoleMode(handle, out var mode))
            return false;

        var desired = mode | EnableProcessedOutput | EnableVirtualTerminalProcessing;
        return SetConsoleMode(handle, desired);
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GetStdHandle(int nStdHandle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetConsoleMode(nint hConsoleHandle, out uint lpMode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleMode(nint hConsoleHandle, uint dwMode);
}
