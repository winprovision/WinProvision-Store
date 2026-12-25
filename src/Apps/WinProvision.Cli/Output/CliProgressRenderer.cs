using System.Globalization;
using WinProvision.Contracts.Operations;

namespace WinProvision.Cli.Output;

/// <summary>
/// Renderizador de progresso síncrono e thread-safe no stderr (nunca usa <see cref="Progress{T}"/>).
/// Em terminal interativo, anima na mesma linha com throttling (~10/s) e restaura o cursor ao concluir.
/// Quando redirecionado, emite uma linha simples por mudança de etapa, sem <c>\r</c> nem ANSI.
/// </summary>
public sealed class CliProgressRenderer : IProgress<OperationProgress>, IDisposable
{
    public const string StatusStage = "cli.status";

    private const string HideCursor = "\x1b[?25l";
    private const string ShowCursor = "\x1b[?25h";
    private const string ClearLine = "\x1b[2K";
    private const int DefaultBarWidth = 20;

    private static readonly Lock ActiveLock = new();
    private static CliProgressRenderer? activeInstance;

    private readonly Lock sync = new();
    private readonly CliWriter writer;
    private readonly string? label;
    private readonly TimeSpan minInterval;
    private readonly Func<DateTimeOffset> clock;
    private readonly bool interactive;
    private readonly bool ansi;
    private readonly int width;
    private readonly CliSymbols symbols;
    private readonly Timer? timer;

    private OperationProgress? lastProgress;
    private string? lastStageVerb;
    private string? lastRedirectedNotice;
    private DateTimeOffset lastDraw = DateTimeOffset.MinValue;
    private int spinnerIndex;
    private int lastLineLength;
    private bool cursorHidden;
    private bool disposed;

    public CliProgressRenderer(
        CliWriter writer,
        string? label = null,
        TimeSpan? minInterval = null,
        bool enableSpinnerTimer = true,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(writer);

        this.writer = writer;
        this.label = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
        this.minInterval = minInterval ?? TimeSpan.FromMilliseconds(100);
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
        interactive = writer.Capabilities.CanAnimate;
        ansi = interactive && writer.Capabilities.Stderr.Color;
        width = Math.Max(1, writer.Capabilities.Stderr.Width);
        symbols = writer.ErrSymbols;

        if (interactive)
        {
            lock (ActiveLock)
                activeInstance = this;

            if (enableSpinnerTimer)
                timer = new Timer(_ => TickSpinner(), null, this.minInterval, this.minInterval);
        }
    }

    /// <summary>Limpa a linha e restaura o cursor do renderizador ativo (usado no segundo Ctrl+C).</summary>
    public static void RestoreActiveCursor()
    {
        CliProgressRenderer? current;
        lock (ActiveLock)
            current = activeInstance;

        current?.Dispose();
    }

    public void Report(OperationProgress value)
    {
        if (value is null)
            return;

        lock (sync)
        {
            if (disposed)
                return;

            var stageVerb = TranslateStage(value.Stage, value.Message);
            var notice = UsefulNotice(value.Message);
            var stageChanged = !string.Equals(stageVerb, lastStageVerb, StringComparison.Ordinal);

            lastProgress = value;

            if (!interactive)
            {
                ReportRedirected(stageVerb, stageChanged, notice);
                return;
            }

            if (notice is not null && !string.Equals(notice, lastRedirectedNotice, StringComparison.Ordinal))
            {
                lastRedirectedNotice = notice;
                EraseLineLocked();
                writer.Warning(notice);
            }

            var now = clock();
            var completed = value.Percentage is >= 100;
            if (!stageChanged && !completed && now - lastDraw < minInterval)
                return;

            lastStageVerb = stageVerb;
            lastDraw = now;
            DrawLocked(stageVerb, value);
        }
    }

    /// <summary>Atualiza apenas o texto do pacote/posição atual sem criar outro renderizador.</summary>
    public void Clear()
    {
        lock (sync)
        {
            if (disposed || !interactive)
                return;

            EraseLineLocked();
        }
    }

    public void Dispose()
    {
        timer?.Dispose();

        lock (sync)
        {
            if (disposed)
                return;

            disposed = true;
            if (interactive)
            {
                EraseLineLocked();
                if (cursorHidden)
                {
                    if (ansi)
                        writer.Stderr.Write(ShowCursor);
                    cursorHidden = false;
                }

                writer.Stderr.Flush();
            }
        }

        lock (ActiveLock)
        {
            if (ReferenceEquals(activeInstance, this))
                activeInstance = null;
        }
    }

    private void TickSpinner()
    {
        lock (sync)
        {
            if (disposed || !interactive || lastProgress is null || lastProgress.Percentage is not null)
                return;

            spinnerIndex = (spinnerIndex + 1) % symbols.Spinner.Count;
            var stageVerb = lastStageVerb ?? TranslateStage(lastProgress.Stage, lastProgress.Message);
            DrawLocked(stageVerb, lastProgress);
        }
    }

    private void ReportRedirected(string stageVerb, bool stageChanged, string? notice)
    {
        if (stageChanged)
        {
            lastStageVerb = stageVerb;
            var line = label is null ? $"  {stageVerb}" : $"  {label}  {stageVerb}";
            writer.Stderr.WriteLine(Truncate(line, width));
        }

        if (notice is not null && !string.Equals(notice, lastRedirectedNotice, StringComparison.Ordinal))
        {
            lastRedirectedNotice = notice;
            writer.Warning(notice);
        }
    }

    private void DrawLocked(string stageVerb, OperationProgress progress)
    {
        if (ansi && !cursorHidden)
        {
            writer.Stderr.Write(HideCursor);
            cursorHidden = true;
        }

        var line = FormatInteractiveLine(stageVerb, progress);
        var maxWidth = Math.Max(1, width - 1);
        line = Truncate(line, maxWidth);

        if (ansi)
        {
            writer.Stderr.Write($"\r{ClearLine}{line}");
        }
        else
        {
            var pad = lastLineLength > line.Length ? new string(' ', lastLineLength - line.Length) : string.Empty;
            writer.Stderr.Write($"\r{line}{pad}");
        }

        lastLineLength = line.Length;
        writer.Stderr.Flush();
    }

    private void EraseLineLocked()
    {
        if (lastLineLength == 0)
            return;

        if (ansi)
            writer.Stderr.Write($"\r{ClearLine}");
        else
            writer.Stderr.Write($"\r{new string(' ', lastLineLength)}\r");

        lastLineLength = 0;
        writer.Stderr.Flush();
    }

    private string FormatInteractiveLine(string stageVerb, OperationProgress progress)
    {
        var prefix = label is null ? $"  {stageVerb,-10}" : $"  {label}   {stageVerb,-10}";

        if (progress.Percentage is { } rawPercent)
        {
            var percent = Math.Clamp(rawPercent, 0, 100);
            var barWidth = Math.Min(DefaultBarWidth, Math.Max(6, width - prefix.Length - 24));
            var bar = RenderBar(percent, barWidth);
            var percentText = $"{Math.Round(percent),3:0}%";
            var bytes = progress.BytesProcessed is { } processed && progress.TotalBytes is > 0
                ? $"  {FormatBytes(processed, progress.TotalBytes.Value)}"
                : string.Empty;
            return $"{prefix}  [{bar}]  {percentText}{bytes}";
        }

        var frame = symbols.Spinner[spinnerIndex % symbols.Spinner.Count];
        return $"{prefix}  {frame}";
    }

    private string RenderBar(double percent, int barWidth)
    {
        var filled = (int)Math.Round(percent / 100.0 * barWidth);
        filled = Math.Clamp(filled, 0, barWidth);
        var empty = barWidth - filled;
        return string.Concat(
            Enumerable.Repeat(symbols.BarFilled, filled)
                .Concat(Enumerable.Repeat(symbols.BarEmpty, empty)));
    }

    public static string TranslateStage(string? stage, string? message = null)
    {
        if (string.Equals(stage, StatusStage, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(message))
            return message.Trim();

        var key = stage?.Trim().ToLowerInvariant() ?? string.Empty;

        // Mensagem explícita em estágios genéricos (ex.: winget.com / catalog.installer) tem prioridade.
        if (message is { Length: > 0 } text)
        {
            if (text.StartsWith("Baixando", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("Obtendo", StringComparison.OrdinalIgnoreCase))
                return "Baixando";
            if (text.StartsWith("Removendo", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("Desinstalando", StringComparison.OrdinalIgnoreCase))
                return "Removendo";
            if (text.StartsWith("Verificando", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("Conferindo", StringComparison.OrdinalIgnoreCase))
                return "Verificando";
            if (text.StartsWith("Instalando", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("Registrando", StringComparison.OrdinalIgnoreCase))
                return "Instalando";
            if (text.StartsWith("Preparando", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("Extraindo", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("Reparando", StringComparison.OrdinalIgnoreCase))
                return "Preparando";
        }

        return key switch
        {
            "download" or "winget.download" or "odt-download" or "office-download" or "office-cache" or "receiving"
                => "Baixando",
            "winget.installer" or "chocolatey.installer" or "store.installer" or "catalog.installer" or "installer"
                or "install-options" or "odt-install" or "office-install" or "office" or "packages" or "winget.com"
                => "Instalando",
            "local.uninstaller" or "winget.uninstall" or "office-uninstall" or "office-scrub" or "appx"
                => "Removendo",
            "network.check" or "verify" or "checking" or "catalog.route"
                => "Verificando",
            "winget.bootstrap" or "winget.bootstrap.direct" or "chocolatey.bootstrap" or "store.bootstrap"
                or "winps.bootstrap" or "pwsh.bootstrap" or "office-extract" or "office-gethelp" or "defer"
                or "tweaks" or "offline" or "preparing" or "resolving"
                => "Preparando",
            _ => "Processando",
        };
    }

    /// <summary>Extrai apenas avisos úteis ao usuário; linhas brutas de ferramentas externas são descartadas.</summary>
    public static string? UsefulNotice(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return null;

        var trimmed = message.Trim();
        if (trimmed.Contains("Windows Installer ocupado", StringComparison.OrdinalIgnoreCase))
            return "Outra instalação do Windows Installer está em andamento; aguardando.";

        if (trimmed.Contains("repetindo como administrador", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("permissão insuficiente", StringComparison.OrdinalIgnoreCase))
            return "Permissão de administrador necessária; tentando novamente como administrador.";

        if (trimmed.Contains("não aceita administrador", StringComparison.OrdinalIgnoreCase))
            return "O instalador não aceita administrador; tentando sem elevação.";

        if (trimmed.Contains("Falha temporária no download", StringComparison.OrdinalIgnoreCase))
            return "Falha temporária no download; tentando novamente.";

        if (trimmed.Contains("API COM indisponível", StringComparison.OrdinalIgnoreCase))
            return "Usando o modo alternativo do WinGet.";

        if (trimmed.Contains("Tentando o download direto", StringComparison.OrdinalIgnoreCase))
            return "Tentando o download direto.";

        if (trimmed.Contains("executando o desinstalador registrado", StringComparison.OrdinalIgnoreCase))
            return "Usando o desinstalador registrado no Windows.";

        return null;
    }

    public static string FormatBytes(long processed, long total)
    {
        const double Kb = 1024.0;
        const double Mb = 1024.0 * 1024.0;
        const double Gb = 1024.0 * 1024.0 * 1024.0;

        if (total >= Gb)
            return $"{FormatDecimal(processed / Gb)} de {FormatDecimal(total / Gb)} GB";
        if (total >= Mb)
            return $"{FormatDecimal(processed / Mb)} de {FormatDecimal(total / Mb)} MB";
        if (total >= Kb)
            return $"{FormatDecimal(processed / Kb)} de {FormatDecimal(total / Kb)} KB";
        return $"{processed} de {total} B";
    }

    private static string FormatDecimal(double value) =>
        value.ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',');

    private static string Truncate(string text, int maxWidth)
    {
        if (maxWidth <= 0)
            return string.Empty;

        return text.Length <= maxWidth ? text : text[..maxWidth];
    }
}
