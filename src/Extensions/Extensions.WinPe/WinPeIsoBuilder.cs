using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;

namespace WinProvision.Extensions.WinPe;

/// <summary>Executa <c>MakeWinPEMedia /ISO</c> dentro do ambiente definido por <c>DandISetEnv.bat</c>.</summary>
public sealed class WinPeIsoBuilder : IWinPeIsoBuilder
{
    private static readonly TimeSpan MakeIsoTimeout = TimeSpan.FromMinutes(15);

    private readonly IProcessRunner _runner;
    private readonly IElevationService _elevation;
    private readonly IWinPeFileSystem _fileSystem;

    public WinPeIsoBuilder(IProcessRunner runner, IElevationService elevation, IWinPeFileSystem? fileSystem = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _elevation = elevation ?? throw new ArgumentNullException(nameof(elevation));
        _fileSystem = fileSystem ?? new WindowsWinPeFileSystem();
    }

    public async Task<OperationResult> CreateIsoAsync(
        WinPeEnvironmentStatus status,
        WinPeWorkspace workspace,
        string isoPath,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(workspace);

        if (!status.IsReady || string.IsNullOrWhiteSpace(status.KitsRoot))
            return Invalid(status.Message ?? "O ambiente ADK/WinPE não está pronto.");
        if (!WinPeCommandPath.IsSafe(workspace.Root) || !_fileSystem.FileExists(workspace.BootWimPath))
            return Invalid("Diretório de trabalho do WinPE inválido ou sem boot.wim.");
        if (!WinPeCommandPath.IsSafe(isoPath) || !isoPath.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
            return Invalid("Informe o caminho absoluto de um arquivo .iso sem os caracteres & | < > ^ % ! \".");

        // Sem /f: nunca sobrescrever um arquivo do usuário, e só apagar o que nós mesmos criarmos.
        if (_fileSystem.FileExists(isoPath) || _fileSystem.DirectoryExists(isoPath))
            return Invalid($"O destino '{isoPath}' já existe.");

        var setEnv = Path.Combine(status.KitsRoot, "Assessment and Deployment Kit", "Deployment Tools", "DandISetEnv.bat");
        if (!_fileSystem.FileExists(setEnv))
            return OperationResult.Fail(OperationErrorCode.ProviderUnavailable, $"'{setEnv}' não encontrado.");

        var command = await _elevation.PrepareAsync(
            Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            ["/d", "/s", "/c", "call", setEnv, "&&", "MakeWinPEMedia", "/ISO", workspace.Root, isoPath],
            cancellationToken).ConfigureAwait(false);
        if (!command.IsSuccess || command.Value is null)
            return new OperationResult(command.Status, command.ErrorCode, command.Message);

        progress?.Report(new OperationProgress("winpe.iso", null, "Gerando a ISO do WinPE..."));

        var succeeded = false;
        var mayStillBeRunning = false;
        try
        {
            var run = await _runner.RunAsync(
                new ProcessRunOptions(command.Value.FileName, command.Value.Arguments, Timeout: MakeIsoTimeout, CloseStandardInput: true),
                cancellationToken).ConfigureAwait(false);

            if (run.TimedOut)
                return OperationResult.Fail(OperationErrorCode.Timeout, "O MakeWinPEMedia excedeu o tempo limite.");

            if (run.ExitCode != 0)
            {
                var detail = string.IsNullOrWhiteSpace(run.StandardError) ? run.StandardOutput : run.StandardError;
                return OperationResult.Fail(
                    OperationErrorCode.ProcessNonZeroExit, $"O MakeWinPEMedia falhou: {detail.Trim()}", run.ExitCode);
            }

            if (!_fileSystem.FileExists(isoPath))
                return OperationResult.Fail(OperationErrorCode.Unknown, $"O MakeWinPEMedia terminou sem gerar '{isoPath}'.");

            succeeded = true;
            progress?.Report(new OperationProgress("winpe.iso", 100, "ISO do WinPE criada."));
            return OperationResult.Ok($"ISO criada em '{isoPath}'.");
        }
        catch (ProcessStillRunningException)
        {
            mayStillBeRunning = true;
            throw;
        }
        finally
        {
            if (!succeeded && !mayStillBeRunning)
                TryDelete(isoPath);
        }
    }

    private void TryDelete(string file)
    {
        try
        {
            if (_fileSystem.FileExists(file))
                _fileSystem.DeleteFile(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Não foi possível remover '{file}': {ex.Message}");
        }
    }

    private static OperationResult Invalid(string message) =>
        OperationResult.Fail(OperationErrorCode.InvalidArgument, message);
}
