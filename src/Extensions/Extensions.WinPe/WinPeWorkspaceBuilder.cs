using System.Buffers;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;

namespace WinProvision.Extensions.WinPe;

/// <summary>
/// Executa <c>copype amd64</c> dentro do ambiente definido por <c>DandISetEnv.bat</c>.
/// </summary>
public sealed class WinPeWorkspaceBuilder : IWinPeWorkspaceBuilder
{
    // O caminho atravessa o cmd.exe: estes caracteres mudariam o comando mesmo vindo como argumento separado.
    private static readonly SearchValues<char> CmdMetacharacters = SearchValues.Create("&|<>^%!\"");

    private static readonly TimeSpan CopypeTimeout = TimeSpan.FromMinutes(10);

    private readonly IProcessRunner _runner;
    private readonly IElevationService _elevation;
    private readonly IWinPeFileSystem _fileSystem;

    public WinPeWorkspaceBuilder(IProcessRunner runner, IElevationService elevation, IWinPeFileSystem? fileSystem = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _elevation = elevation ?? throw new ArgumentNullException(nameof(elevation));
        _fileSystem = fileSystem ?? new WindowsWinPeFileSystem();
    }

    public async Task<OperationResult<WinPeWorkspace>> CreateAsync(
        WinPeEnvironmentStatus status,
        string workDirectory,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(status);

        if (!status.IsReady || string.IsNullOrWhiteSpace(status.KitsRoot))
            return Fail(OperationErrorCode.InvalidArgument, status.Message ?? "O ambiente ADK/WinPE não está pronto.");

        if (string.IsNullOrWhiteSpace(workDirectory)
            || !Path.IsPathFullyQualified(workDirectory)
            || workDirectory.AsSpan().ContainsAny(CmdMetacharacters))
            return Fail(OperationErrorCode.InvalidArgument, "Informe um caminho absoluto sem os caracteres & | < > ^ % ! \".");

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workDirectory));

        // O copype recusa destino existente; e só podemos limpar o que nós mesmos criarmos.
        if (_fileSystem.DirectoryExists(root) || _fileSystem.FileExists(root))
            return Fail(OperationErrorCode.InvalidArgument, $"O destino '{root}' já existe.");

        var setEnv = Path.Combine(status.KitsRoot, "Assessment and Deployment Kit", "Deployment Tools", "DandISetEnv.bat");
        if (!_fileSystem.FileExists(setEnv))
            return Fail(OperationErrorCode.ProviderUnavailable, $"'{setEnv}' não encontrado.");

        var command = await _elevation.PrepareAsync(
            Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            ["/d", "/s", "/c", "call", setEnv, "&&", "copype", "amd64", root],
            cancellationToken).ConfigureAwait(false);
        if (!command.IsSuccess || command.Value is null)
            return new OperationResult<WinPeWorkspace>(command.Status, null, command.ErrorCode, command.Message);

        progress?.Report(new OperationProgress("winpe.copype", null, "Criando o diretório de trabalho do WinPE..."));

        var succeeded = false;
        var mayStillBeRunning = false;
        try
        {
            var run = await _runner.RunAsync(
                new ProcessRunOptions(command.Value.FileName, command.Value.Arguments, Timeout: CopypeTimeout, CloseStandardInput: true),
                cancellationToken).ConfigureAwait(false);

            if (run.TimedOut)
                return Fail(OperationErrorCode.Timeout, "O copype excedeu o tempo limite.");

            if (run.ExitCode != 0)
            {
                var detail = string.IsNullOrWhiteSpace(run.StandardError) ? run.StandardOutput : run.StandardError;
                return Fail(OperationErrorCode.ProcessNonZeroExit, $"O copype falhou: {detail.Trim()}", run.ExitCode);
            }

            var media = Path.Combine(root, "media");
            var bootWim = Path.Combine(media, "sources", "boot.wim");
            if (!_fileSystem.FileExists(bootWim))
                return Fail(OperationErrorCode.Unknown, $"O copype terminou sem gerar '{bootWim}'.");

            succeeded = true;
            progress?.Report(new OperationProgress("winpe.copype", 100, "Diretório de trabalho do WinPE criado."));
            return OperationResults.Ok(new WinPeWorkspace(root, media, bootWim));
        }
        catch (ProcessStillRunningException)
        {
            mayStillBeRunning = true;
            throw;
        }
        finally
        {
            if (!succeeded && !mayStillBeRunning)
                TryDelete(root);
        }
    }

    private void TryDelete(string directory)
    {
        try
        {
            if (_fileSystem.DirectoryExists(directory))
                _fileSystem.DeleteDirectory(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A falha original do copype é a que interessa; a sobra será recusada na próxima tentativa.
            AppLog.Warn($"Não foi possível remover '{directory}': {ex.Message}");
        }
    }

    private static OperationResult<WinPeWorkspace> Fail(OperationErrorCode code, string message, int? exitCode = null) =>
        OperationResults.Fail<WinPeWorkspace>(code, message, exitCode);
}
