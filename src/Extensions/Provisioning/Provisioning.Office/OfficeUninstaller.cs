// Conceito do detector e do serviço de remoção do WinProvision-Store (MIT), reescrito.
using System.IO.Compression;
using Microsoft.Win32;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.Security;
using WinProvision.Core.Storage;

namespace WinProvision.Providers.Provisioning.Office;

/// <summary>Obtém o <c>GetHelpCmd</c> oficial, usado na remoção agressiva.</summary>
public interface IGetHelpCmdSource
{
    /// <summary>Extrai o pacote verificado em <paramref name="directory"/> e devolve o caminho do executável.</summary>
    Task<OperationResult<string>> ExtractAsync(
        string directory, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// Baixa o pacote do <c>GetHelpCmd</c> (HTTPS com destino final em <c>download.microsoft.com</c>) e o guarda por 60 dias:
/// cada versão expira 90 dias depois de criada. Não passa pelo <c>IDownloadService</c> porque o endereço é o da versão
/// atual e não tem SHA-256 fixo; a confiança vem do destino do download e da assinatura Authenticode.
/// </summary>
public sealed class GetHelpCmdSource(
    HttpMessageHandler? handler = null,
    string? cacheDirectory = null,
    Func<string, bool>? isTrusted = null) : IGetHelpCmdSource
{
    public static Uri Url { get; } = new("https://aka.ms/SaRA_EnterpriseVersionFiles");

    private const long MaxBytes = 256L * 1024 * 1024;
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromDays(60);

    private readonly string _cache = cacheDirectory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinProvision", "GetHelpCmd");

    private readonly Func<string, bool> _isTrusted =
        isTrusted ?? (path => AuthenticodeVerifier.IsSignedBy(path, "Microsoft Corporation"));

    public async Task<OperationResult<string>> ExtractAsync(
        string directory, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var zip = Path.Combine(_cache, "GetHelpCmd.zip");
        try
        {
            if (!File.Exists(zip) || DateTime.UtcNow - File.GetLastWriteTimeUtc(zip) >= CacheLifetime)
            {
                Directory.CreateDirectory(_cache);
                progress?.Report(new OperationProgress("office-gethelp", Message: "Baixando o GetHelpCmd da Microsoft."));
                var partial = zip + ".partial";
                var fetched = await MicrosoftDownload
                    .FetchAsync(Url, partial, MaxBytes, "o GetHelpCmd", handler, cancellationToken)
                    .ConfigureAwait(false);
                if (!fetched.IsSuccess)
                    return OperationResults.Fail<string>(fetched.ErrorCode, fetched.Message!);
                File.Move(partial, zip, overwrite: true);
            }

            // Sempre numa pasta nova: nada que já estava lá é carregado pelo executável elevado.
            await ZipFile.ExtractToDirectoryAsync(zip, directory, cancellationToken).ConfigureAwait(false);
            var executable = Directory.EnumerateFiles(directory, "GetHelpCmd.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (executable is null || !_isTrusted(executable))
            {
                File.Delete(zip);
                return OperationResults.Fail<string>(OperationErrorCode.HashMismatch,
                    "O pacote baixado não traz um GetHelpCmd.exe assinado pela Microsoft.");
            }

            return OperationResults.Ok(executable);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return OperationResults.Fail<string>(OperationErrorCode.Unknown, $"Falha ao preparar o GetHelpCmd: {ex.Message}");
        }
    }
}

/// <summary>Uma entrada de desinstalação Click-to-Run do registro.</summary>
public sealed record OfficeUninstallEntry(string DisplayName, string UninstallString);

/// <summary>
/// Remove o Office Click-to-Run em duas camadas: a desinstalação registrada (<c>OfficeClickToRun.exe</c>) e, se ela falhar
/// ou sobrar instalação, o cenário <c>OfficeScrubScenario</c> do GetHelpCmd. Tudo roda elevado e só com assinatura Microsoft.
/// </summary>
public sealed class OfficeUninstaller(
    IRegistryService registry,
    IProcessRunner processRunner,
    IGetHelpCmdSource getHelpCmd,
    IElevationService? elevation = null,
    Func<string, bool>? isTrusted = null,
    Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private const string ClickToRun = "OfficeClickToRun.exe";
    private static readonly TimeSpan UninstallTimeout = TimeSpan.FromHours(1);
    private static readonly TimeSpan SettleInterval = TimeSpan.FromSeconds(5);
    private const int SettleAttempts = 24;

    private static readonly string[] UninstallRoots =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
    ];

    private readonly Func<string, bool> _isTrusted =
        isTrusted ?? (path => AuthenticodeVerifier.IsSignedBy(path, "Microsoft Corporation"));

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public IReadOnlyList<OfficeUninstallEntry> FindEntries()
    {
        var entries = new List<OfficeUninstallEntry>();
        foreach (var root in UninstallRoots)
        {
            foreach (var name in registry.GetSubKeyNames(RegistryHive.LocalMachine, root, RegistryView.Registry64))
            {
                var key = $@"{root}\{name}";
                var command = registry.GetString(RegistryHive.LocalMachine, key, "UninstallString", RegistryView.Registry64);
                if (command?.Contains(ClickToRun, StringComparison.OrdinalIgnoreCase) != true)
                    continue;
                var display = registry.GetString(RegistryHive.LocalMachine, key, "DisplayName", RegistryView.Registry64);
                entries.Add(new OfficeUninstallEntry(display ?? "Microsoft Office", command));
            }
        }

        return entries;
    }

    private bool IsPresent() => FindEntries().Count > 0 || new OfficeInventory(registry).Read() is not null;

    /// <param name="aggressive">Vai direto para o GetHelpCmd, mesmo sem instalação detectada (limpeza de restos).</param>
    public async Task<OperationResult> UninstallAsync(
        bool aggressive = false, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        string? standardFailure = null;
        if (!aggressive)
        {
            if (!IsPresent())
                return OperationResult.Ok("Nenhum Office Click-to-Run instalado.");

            standardFailure = await RunStandardAsync(progress, cancellationToken).ConfigureAwait(false);
            if (standardFailure is null)
                return OperationResult.Ok("Office removido.");
        }

        var result = await RunAggressiveAsync(progress, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess || standardFailure is null
            ? result
            : OperationResult.Fail(result.ErrorCode, $"{standardFailure} {result.Message}", result.NativeExitCode);
    }

    /// <summary><c>null</c> quando o Office saiu; senão, o motivo.</summary>
    private async Task<string?> RunStandardAsync(IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        var entries = FindEntries();
        if (entries.Count == 0)
            return "Sem desinstalador registrado.";

        foreach (var entry in entries)
        {
            // Uma entrada anterior pode ter removido os demais produtos.
            if (!IsPresent())
                break;

            var command = SplitCommandLine(entry.UninstallString);
            if (command is null || !Path.GetFileName(command[0]).Equals(ClickToRun, StringComparison.OrdinalIgnoreCase)
                || !_isTrusted(command[0]))
                return $"Desinstalador de '{entry.DisplayName}' recusado: exige {ClickToRun} assinado pela Microsoft.";

            progress?.Report(new OperationProgress("office-uninstall", Message: $"Removendo {entry.DisplayName}."));
            var run = await RunElevatedAsync(command[0], [.. command.Skip(1), "DisplayLevel=False"], cancellationToken)
                .ConfigureAwait(false);
            if (!run.IsSuccess)
                return $"A desinstalação padrão falhou: {run.Message}";
        }

        // O Click-to-Run pode devolver o controle antes de terminar de apagar o registro.
        for (var attempt = 0; IsPresent(); attempt++)
        {
            if (attempt == SettleAttempts)
                return "A desinstalação padrão terminou, mas o Office continua instalado.";
            await _delay(SettleInterval, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    private async Task<OperationResult> RunAggressiveAsync(
        IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        var work = Path.Combine(Path.GetTempPath(), "WinProvision-GetHelp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var tool = await getHelpCmd.ExtractAsync(work, progress, cancellationToken).ConfigureAwait(false);
            if (tool.Value is null)
                return OperationResult.Fail(tool.ErrorCode, tool.Message ?? "GetHelpCmd indisponível.");

            progress?.Report(new OperationProgress("office-scrub", Message: "Limpeza completa do Office (GetHelpCmd)."));
            var run = await RunElevatedAsync(
                    tool.Value, ["-S", "OfficeScrubScenario", "-AcceptEula", "-OfficeVersion", "All"], cancellationToken)
                .ConfigureAwait(false);
            if (!run.IsSuccess)
                return run;

            return IsPresent()
                ? OperationResult.Fail(OperationErrorCode.Unknown, "A limpeza terminou, mas o Office continua detectado. Reinicie e tente de novo.")
                : OperationResult.Ok("Office removido pela limpeza completa. Reinicie o computador.");
        }
        finally
        {
            try
            {
                if (Directory.Exists(work))
                    Directory.Delete(work, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Pasta temporária de nome único; sobra é inofensiva.
            }
        }
    }

    private async Task<OperationResult> RunElevatedAsync(
        string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        if (elevation is not null)
        {
            var prepared = await elevation.PrepareAsync(fileName, arguments, cancellationToken).ConfigureAwait(false);
            if (prepared.Value is null)
                return OperationResult.Fail(prepared.ErrorCode, prepared.Message ?? "Elevação exigida.");
            (fileName, arguments) = (prepared.Value.FileName, prepared.Value.Arguments);
        }

        var run = await processRunner
            .RunAsync(new ProcessRunOptions(fileName, arguments, Timeout: UninstallTimeout), cancellationToken)
            .ConfigureAwait(false);
        if (run.TimedOut)
            return OperationResult.Fail(OperationErrorCode.Timeout, "A remoção excedeu o tempo limite.");
        return run.ExitCode == 0
            ? OperationResult.Ok()
            : OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit, $"Código de saída {run.ExitCode}.", run.ExitCode);
    }

    /// <summary>Executável entre aspas seguido de argumentos <c>chave=valor</c>; <c>null</c> se não for esse o formato.</summary>
    private static List<string>? SplitCommandLine(string commandLine)
    {
        var text = commandLine.Trim();
        var end = text.StartsWith('"') ? text.IndexOf('"', 1) : -1;
        if (end < 0)
            return null;

        return [text[1..end], .. text[(end + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries)];
    }
}
