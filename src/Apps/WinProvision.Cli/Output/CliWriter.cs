namespace WinProvision.Cli.Output;

/// <summary>
/// Ponto único de escrita humana da CLI: aplica cor ANSI e símbolos conforme <see cref="TerminalCapabilities"/>.
/// A cor nunca é a única pista — toda mensagem de estado leva símbolo ou palavra.
/// </summary>
public sealed class CliWriter(TextWriter stdout, TextWriter stderr, TerminalCapabilities capabilities)
{
    private const string Reset = "\x1b[0m";
    private const string Bold = "\x1b[1m";
    private const string Green = "\x1b[32m";
    private const string Yellow = "\x1b[33m";
    private const string Red = "\x1b[31m";
    private const string Gray = "\x1b[90m";

    public TextWriter Stdout { get; } = stdout;

    public TextWriter Stderr { get; } = stderr;

    public TerminalCapabilities Capabilities { get; } = capabilities;

    public CliSymbols OutSymbols => Capabilities.Stdout.Symbols;

    public CliSymbols ErrSymbols => Capabilities.Stderr.Symbols;

    public void Title(string text) => WriteStyled(Stdout, Capabilities.Stdout, Bold, text);

    public void Success(string text)
    {
        var symbol = Paint(Capabilities.Stdout, Green, OutSymbols.Success);
        Stdout.WriteLine($"  {symbol} {text}");
    }

    public void Warning(string text)
    {
        var prefix = Paint(Capabilities.Stderr, Yellow, $"Aviso: {text}");
        Stderr.WriteLine(prefix);
    }

    public void Error(string text)
    {
        var prefix = Paint(Capabilities.Stderr, Red, $"Erro: {text}");
        Stderr.WriteLine(prefix);
    }

    public void ErrorDetail(string label, string text)
    {
        var styledLabel = Paint(Capabilities.Stderr, Gray, $"{label}:");
        Stderr.WriteLine($"  {styledLabel} {text}");
    }

    public void Summary(string text) => Stdout.WriteLine(text);

    public void Secondary(string text) => WriteStyled(Stdout, Capabilities.Stdout, Gray, text);

    public void ErrorSecondary(string text) => WriteStyled(Stderr, Capabilities.Stderr, Gray, text);

    public void FailedItem(string text)
    {
        var symbol = Paint(Capabilities.Stdout, Red, OutSymbols.Failure);
        Stdout.WriteLine($"  {symbol} {text}");
    }

    public void BlankLine() => Stdout.WriteLine();

    public string FormatSuccess(string text) => Paint(Capabilities.Stdout, Green, text);

    public string FormatWarning(string text) => Paint(Capabilities.Stdout, Yellow, text);

    public string FormatError(string text) => Paint(Capabilities.Stdout, Red, text);

    public string FormatSecondary(string text) => Paint(Capabilities.Stdout, Gray, text);

    private static void WriteStyled(TextWriter writer, StreamCapabilities stream, string code, string text) =>
        writer.WriteLine(Paint(stream, code, text));

    private static string Paint(StreamCapabilities stream, string code, string text) =>
        stream.Color ? $"{code}{text}{Reset}" : text;
}
