using System.Runtime.InteropServices;
using System.Text;
using WinProvision.Core.Diagnostics;

namespace WinProvision.Gui.Shell;

/// <summary>
/// Formata e persiste relatórios de falha sanitizados em disco, com escrita atômica e rotação dos mais antigos.
/// </summary>
public static class CrashReportWriter
{
    public const int MaxCrashFiles = 10;

    private const int MaxInnerExceptionDepth = 3;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static string DefaultLogsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinProvision", "Logs");

    public static string FormatReport(Exception exception, string source, string? appVersion = null, DateTimeOffset? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var timestamp = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var version = string.IsNullOrWhiteSpace(appVersion) ? "unknown" : appVersion;
        var origin = string.IsNullOrWhiteSpace(source) ? "unknown" : source;

        var sb = new StringBuilder();
        sb.AppendLine("WinProvision Store Crash Report");
        sb.AppendLine($"Timestamp (UTC): {timestamp:O}");
        sb.AppendLine($"App version: {version}");
        sb.AppendLine($"Source: {origin}");
        sb.AppendLine($"OS: {Environment.OSVersion.VersionString} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($"Runtime: {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine();

        var current = exception;
        for (var depth = 0; current is not null && depth <= MaxInnerExceptionDepth; depth++)
        {
            sb.AppendLine(depth == 0 ? "Exception:" : $"InnerException[{depth}]:");
            sb.AppendLine($"  Type: {current.GetType().FullName}");
            sb.AppendLine($"  Message: {current.Message}");
            if (!string.IsNullOrWhiteSpace(current.StackTrace))
            {
                sb.AppendLine("  StackTrace:");
                sb.AppendLine(current.StackTrace);
            }

            current = current.InnerException;
            if (current is not null && depth < MaxInnerExceptionDepth)
                sb.AppendLine();
        }

        return LogSanitizer.Sanitize(sb.ToString());
    }

    public static string? TryWrite(string logsDirectory, Exception exception, string source, string? appVersion = null, DateTimeOffset? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(logsDirectory))
            return null;

        ArgumentNullException.ThrowIfNull(exception);

        var timestamp = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var report = FormatReport(exception, source, appVersion, timestamp);
        string? tempPath = null;

        try
        {
            Directory.CreateDirectory(logsDirectory);

            var fileName = $"crash-{timestamp:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.log";
            var targetPath = Path.Combine(logsDirectory, fileName);
            tempPath = targetPath + ".tmp";

            File.WriteAllText(tempPath, report, Utf8NoBom);
            File.Move(tempPath, targetPath, overwrite: true);
            tempPath = null;

            RotateOldReports(logsDirectory);
            return targetPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (tempPath is not null)
            {
                try
                {
                    if (File.Exists(tempPath))
                        File.Delete(tempPath);
                }
                catch
                {
                    // Ignora falha ao limpar arquivo temporário.
                }
            }

            return null;
        }
    }

    private static void RotateOldReports(string logsDirectory)
    {
        try
        {
            var dir = new DirectoryInfo(logsDirectory);
            var files = dir.GetFiles("crash-*.log", SearchOption.TopDirectoryOnly)
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .ThenByDescending(file => file.Name, StringComparer.Ordinal)
                .Skip(MaxCrashFiles);

            foreach (var oldFile in files)
            {
                try
                {
                    oldFile.Delete();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Mantém o fluxo resiliente mesmo se um arquivo antigo estiver em uso.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Rotação é melhor esforço e não deve falhar a gravação do relatório atual.
        }
    }
}
