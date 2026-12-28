namespace WinProvision.Core.Process;

public sealed record ProcessRunOptions(
    string FileName,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory = null,
    TimeSpan? Timeout = null,
    IReadOnlyDictionary<string, string>? EnvironmentVariables = null,
    Action<string>? OnStandardOutput = null,
    Action<string>? OnStandardError = null,
    // Redireciona e fecha o stdin logo após iniciar: programas que perguntam "[y/n]" falham na hora em vez de esperar para sempre.
    bool CloseStandardInput = false,
    // Texto enviado ao stdin (UTF-8 sem BOM) e fechado em seguida; evita o limite de 8191 caracteres do cmd.exe.
    string? StandardInput = null,
    // Lê a saída na página de código OEM do Windows em vez de UTF-8, para ferramentas como diskpart, bcdboot e reagentc.
    bool OemOutput = false);

public sealed record ProcessRunResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    bool TimedOut);

/// <summary>
/// Shared process execution service used by all provider modules instead of spawning raw Process instances.
/// </summary>
public interface IProcessRunner
{
    Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default);
}
