using System.Globalization;
using System.Text;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Diagnostics;

namespace WinProvision.Extensions.WinPe.Agent;

/// <summary>
/// Grava o log da sessão do agente em arquivo texto (<c>winprovision-pe.log</c>) e JSONL (<c>winprovision-pe.jsonl</c>),
/// sempre sanitizando segredos via <see cref="LogSanitizer"/> e senhas conhecidas da configuração.
/// </summary>
public sealed class WinPeAgentLogger
{
    public const string TextLogFileName = "winprovision-pe.log";
    public const string JsonlLogFileName = "winprovision-pe.jsonl";

    private readonly IWinPePartitionFileSystem _fileSystem;
    private readonly IWinPeConsole _console;
    private readonly TimeProvider _timeProvider;
    private readonly List<string> _textLines = [];
    private readonly List<string> _jsonlLines = [];
    private readonly List<string> _secrets = [];
    private readonly object _gate = new();

    public string TextLogPath { get; }
    public string JsonlLogPath { get; }

    public WinPeAgentLogger(
        string logDirectory,
        IWinPePartitionFileSystem? fileSystem = null,
        IWinPeConsole? console = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logDirectory);
        _fileSystem = fileSystem ?? Disk.RealWinPePartitionFileSystem.Instance;
        _console = console ?? SystemWinPeConsole.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        TextLogPath = Path.Combine(logDirectory, TextLogFileName);
        JsonlLogPath = Path.Combine(logDirectory, JsonlLogFileName);
    }

    /// <summary>Registra senhas conhecidas (proxy/SMB) para garantia adicional de redação em todas as saídas.</summary>
    public void RegisterSecret(string? secret)
    {
        if (string.IsNullOrEmpty(secret))
            return;

        lock (_gate)
        {
            if (!_secrets.Contains(secret))
                _secrets.Add(secret);
        }
    }

    public void RegisterConfigSecrets(WinPeAutonomousConfig? config)
    {
        if (config is null)
            return;

        RegisterSecret(config.Network?.Proxy?.Password);
        RegisterSecret(config.Ffu?.Destination?.Password);
    }

    public void Info(string stage, string message, bool printToConsole = true) =>
        Write("INFO", stage, message, printToConsole);

    public void Warn(string stage, string message, bool printToConsole = true) =>
        Write("WARN", stage, message, printToConsole);

    public void Error(string stage, string message, bool printToConsole = true) =>
        Write("ERROR", stage, message, printToConsole);

    public string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var result = LogSanitizer.Sanitize(text);
        lock (_gate)
        {
            foreach (var secret in _secrets)
            {
                result = result.Replace(secret, LogSanitizer.Redacted, StringComparison.Ordinal);
                var escaped = Uri.EscapeDataString(secret);
                if (escaped.Length > 0)
                    result = result.Replace(escaped, LogSanitizer.Redacted, StringComparison.OrdinalIgnoreCase);
            }
        }

        return result;
    }

    public void Flush()
    {
        string textContent;
        string jsonlContent;
        lock (_gate)
        {
            textContent = string.Join(Environment.NewLine, _textLines) + Environment.NewLine;
            jsonlContent = string.Join(Environment.NewLine, _jsonlLines) + Environment.NewLine;
        }

        try
        {
            _fileSystem.WriteAllText(TextLogPath, textContent);
            _fileSystem.WriteAllText(JsonlLogPath, jsonlContent);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _console.WriteLine($"[WARN] Não foi possível gravar o log em '{TextLogPath}': {ex.Message}");
        }
    }

    /// <summary>Copia os logs da sessão (e opcionalmente o <c>dism.log</c>) para o Windows aplicado em <c>W:\Windows\Panther\</c>.</summary>
    public async Task<string?> CopyLogsToWindowsAsync(
        char windowsVolumeLetter,
        string? dismLogPath,
        CancellationToken cancellationToken = default)
    {
        Flush();

        var pantherDir = Path.Combine($"{char.ToUpperInvariant(windowsVolumeLetter)}:\\", "Windows", "Panther");
        var windowsDir = Path.Combine($"{char.ToUpperInvariant(windowsVolumeLetter)}:\\", "Windows");
        if (!_fileSystem.DirectoryExists(windowsDir) && !_fileSystem.DirectoryExists(pantherDir))
            return null;

        try
        {
            _fileSystem.CreateDirectory(pantherDir);
            var targetText = Path.Combine(pantherDir, TextLogFileName);
            var targetJsonl = Path.Combine(pantherDir, JsonlLogFileName);

            if (_fileSystem.FileExists(TextLogPath))
                await _fileSystem.CopyFileAsync(TextLogPath, targetText, cancellationToken).ConfigureAwait(false);
            if (_fileSystem.FileExists(JsonlLogPath))
                await _fileSystem.CopyFileAsync(JsonlLogPath, targetJsonl, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(dismLogPath) && _fileSystem.FileExists(dismLogPath))
            {
                await _fileSystem.CopyFileAsync(
                    dismLogPath,
                    Path.Combine(pantherDir, "winprovision-dism.log"),
                    cancellationToken).ConfigureAwait(false);
            }

            return targetText;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Warn("logs.copy", $"Não foi possível copiar os logs para '{pantherDir}': {ex.Message}");
            return null;
        }
    }

    /// <summary>Copia os logs para <c>&lt;mediaRoot&gt;\WinProvision\Logs\</c> quando a mídia é gravável.</summary>
    public async Task CopyLogsToMediaAsync(string? mediaRoot, string? dismLogPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(mediaRoot))
            return;

        Flush();
        try
        {
            var logsDir = Path.Combine(mediaRoot, WinPeConfigLoader.WinProvisionFolderName, "Logs");
            _fileSystem.CreateDirectory(logsDir);

            if (_fileSystem.FileExists(TextLogPath))
                await _fileSystem.CopyFileAsync(TextLogPath, Path.Combine(logsDir, TextLogFileName), cancellationToken).ConfigureAwait(false);
            if (_fileSystem.FileExists(JsonlLogPath))
                await _fileSystem.CopyFileAsync(JsonlLogPath, Path.Combine(logsDir, JsonlLogFileName), cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(dismLogPath) && _fileSystem.FileExists(dismLogPath))
                await _fileSystem.CopyFileAsync(dismLogPath, Path.Combine(logsDir, "winprovision-dism.log"), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Mídia pode ser ISO somente-leitura; não é erro fatal.
            Warn("logs.media", $"Mídia somente leitura ou indisponível para gravação de logs: {ex.Message}", printToConsole: false);
        }
    }

    private void Write(string level, string stage, string message, bool printToConsole)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
        var clean = Sanitize(message);
        var textLine = $"[{now}] [{level}] [{stage}] {clean}";

        var record = new WinPeAgentLogRecord
        {
            TimestampUtc = now,
            Level = level,
            Stage = stage,
            Message = clean,
        };
        var jsonLine = WinPeConfigSerializer.SerializeAgentLogRecord(record)
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);

        lock (_gate)
        {
            _textLines.Add(textLine);
            _jsonlLines.Add(jsonLine);
        }

        if (printToConsole)
            _console.WriteLine($"[{level}] {clean}");
    }
}
