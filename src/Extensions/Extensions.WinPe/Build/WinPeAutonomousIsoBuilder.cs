using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Process;

namespace WinProvision.Extensions.WinPe.Build;

/// <summary>
/// Gera a imagem ISO da mídia WinPE autônoma diretamente via <c>oscdimg.exe</c> do Windows ADK,
/// com argumentos passados em lista (sem <c>cmd.exe</c>). Exige o marcador de staging do WinProvision,
/// nunca sobrescreve um arquivo existente e remove apenas a ISO parcial criada por esta execução em caso de falha.
/// </summary>
public sealed class WinPeAutonomousIsoBuilder : IWinPeAutonomousIsoBuilder
{
    private static readonly TimeSpan OscdimgTimeout = TimeSpan.FromMinutes(20);

    private readonly IProcessRunner _runner;
    private readonly IWinPeBuildFileSystem _fileSystem;

    public WinPeAutonomousIsoBuilder(
        IProcessRunner runner,
        IWinPeBuildFileSystem? fileSystem = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _fileSystem = fileSystem ?? RealWinPeBuildFileSystem.Instance;
    }

    public async Task<OperationResult<WinPeAutonomousIsoBuildResult>> BuildAsync(
        WinPeAutonomousIsoBuildRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Environment);

        cancellationToken.ThrowIfCancellationRequested();

        // 1. Validar ADK e binários de oscdimg.
        var env = request.Environment;
        if (!env.IsReady || string.IsNullOrWhiteSpace(env.KitsRoot))
        {
            return Fail(
                OperationErrorCode.ProviderUnavailable,
                env.Message ?? "O ambiente Windows ADK / WinPE não está pronto.");
        }

        var oscdimgDir = Path.Combine(
            env.KitsRoot,
            "Assessment and Deployment Kit",
            "Deployment Tools",
            "amd64",
            "Oscdimg");

        var oscdimgExe = Path.Combine(oscdimgDir, "oscdimg.exe");
        var etfsbootPath = Path.Combine(oscdimgDir, "etfsboot.com");
        var efisysFileName = request.BootWithoutPrompt ? "efisys_noprompt.bin" : "efisys.bin";
        var efisysPath = Path.Combine(oscdimgDir, efisysFileName);

        if (!_fileSystem.FileExists(oscdimgExe))
            return Fail(OperationErrorCode.ProviderUnavailable, $"oscdimg.exe não encontrado em '{oscdimgExe}'.");
        if (!_fileSystem.FileExists(etfsbootPath))
            return Fail(OperationErrorCode.ProviderUnavailable, $"etfsboot.com não encontrado em '{etfsbootPath}'.");
        if (!_fileSystem.FileExists(efisysPath))
            return Fail(OperationErrorCode.ProviderUnavailable, $"'{efisysFileName}' não encontrado em '{efisysPath}'.");

        // 2. Validar pasta de staging e marcador obrigatório.
        if (string.IsNullOrWhiteSpace(request.MediaDirectory) || !Path.IsPathFullyQualified(request.MediaDirectory))
            return Fail(OperationErrorCode.InvalidArgument, "Informe um caminho absoluto para a pasta de staging da mídia.");

        var mediaDir = NormalizeDirectoryPath(request.MediaDirectory);
        if (!_fileSystem.DirectoryExists(mediaDir))
            return Fail(OperationErrorCode.PackageNotFound, $"Pasta de staging da mídia não encontrada: '{mediaDir}'.");

        var markerPath = Path.Combine(mediaDir, WinPeAutonomousMediaStager.MediaMarkerFileName);
        if (!_fileSystem.FileExists(markerPath))
        {
            return Fail(
                OperationErrorCode.InvalidArgument,
                $"A pasta '{mediaDir}' não possui o marcador de staging do WinProvision ('{WinPeAutonomousMediaStager.MediaMarkerFileName}').");
        }

        var bootWimPath = Path.Combine(mediaDir, "sources", "boot.wim");
        if (!_fileSystem.FileExists(bootWimPath))
            return Fail(OperationErrorCode.PackageNotFound, $"Arquivo obrigatório 'sources\\boot.wim' ausente em '{mediaDir}'.");

        var uefiBootPath = Path.Combine(mediaDir, "EFI", "Boot", "bootx64.efi");
        if (!_fileSystem.FileExists(uefiBootPath))
            return Fail(OperationErrorCode.PackageNotFound, $"Arquivo obrigatório 'EFI\\Boot\\bootx64.efi' ausente em '{mediaDir}'.");

        // 3. Validar caminho da ISO: absoluto, .iso, fora da pasta de staging, e não existente.
        if (string.IsNullOrWhiteSpace(request.OutputIsoPath)
            || !Path.IsPathFullyQualified(request.OutputIsoPath)
            || !request.OutputIsoPath.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
        {
            return Fail(OperationErrorCode.InvalidArgument, "Informe um caminho absoluto terminado em '.iso' para o arquivo de saída.");
        }

        var outputIsoPath = Path.GetFullPath(request.OutputIsoPath);
        if (IsPathInsideOrEqual(outputIsoPath, mediaDir))
        {
            return Fail(
                OperationErrorCode.InvalidArgument,
                $"O arquivo ISO de saída ('{outputIsoPath}') deve ficar fora da pasta de staging ('{mediaDir}').");
        }

        // Nunca sobrescrever arquivo ou pasta existente; se já existir, retornar antes do bloco de limpeza.
        if (_fileSystem.FileExists(outputIsoPath) || _fileSystem.DirectoryExists(outputIsoPath))
        {
            return Fail(
                OperationErrorCode.InvalidArgument,
                $"O destino '{outputIsoPath}' já existe. Escolha outro caminho ou remova o arquivo manualmente.");
        }

        var outputParent = Path.GetDirectoryName(outputIsoPath);
        if (!string.IsNullOrEmpty(outputParent) && !_fileSystem.DirectoryExists(outputParent))
            _fileSystem.CreateDirectory(outputParent);

        // 4. Montar argumentos em lista, sem cmd.exe.
        IReadOnlyList<string> arguments =
        [
            "-m",
            "-o",
            "-u2",
            "-udfver102",
            $"-bootdata:2#p0,e,b{etfsbootPath}#pEF,e,b{efisysPath}",
            mediaDir,
            outputIsoPath,
        ];

        progress?.Report(new OperationProgress("winpe.iso", 10, "Gerando imagem ISO com oscdimg.exe..."));

        var succeeded = false;
        var mayStillBeRunning = false;
        try
        {
            var run = await _runner.RunAsync(
                new ProcessRunOptions(
                    FileName: oscdimgExe,
                    Arguments: arguments,
                    Timeout: OscdimgTimeout,
                    CloseStandardInput: true),
                cancellationToken).ConfigureAwait(false);

            if (run.TimedOut)
                return Fail(OperationErrorCode.Timeout, "oscdimg.exe excedeu o tempo limite ao gerar a ISO.");

            if (run.ExitCode != 0)
            {
                var detail = string.IsNullOrWhiteSpace(run.StandardError) ? run.StandardOutput : run.StandardError;
                return Fail(
                    OperationErrorCode.ProcessNonZeroExit,
                    $"oscdimg.exe falhou (código {run.ExitCode}): {detail.Trim()}",
                    run.ExitCode);
            }

            if (!_fileSystem.FileExists(outputIsoPath))
                return Fail(OperationErrorCode.Unknown, $"oscdimg.exe terminou com sucesso, mas '{outputIsoPath}' não foi gerado.");

            var sizeBytes = _fileSystem.GetFileLength(outputIsoPath);
            if (sizeBytes <= 0)
                return Fail(OperationErrorCode.Unknown, $"A ISO gerada em '{outputIsoPath}' está vazia.");

            succeeded = true;
            progress?.Report(new OperationProgress("winpe.iso", 100, "Imagem ISO gerada com sucesso."));
            return OperationResults.Ok(new WinPeAutonomousIsoBuildResult(
                OutputIsoPath: outputIsoPath,
                SizeBytes: sizeBytes,
                BootWithoutPrompt: request.BootWithoutPrompt));
        }
        catch (ProcessStillRunningException)
        {
            mayStillBeRunning = true;
            throw;
        }
        finally
        {
            // Só removemos a ISO parcial que nós mesmos criamos (confirmamos acima que não existia antes).
            if (!succeeded && !mayStillBeRunning)
                TryDeleteFile(outputIsoPath);
        }
    }

    private void TryDeleteFile(string path)
    {
        try
        {
            if (_fileSystem.FileExists(path))
                _fileSystem.DeleteFile(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Não foi possível remover a ISO parcial '{path}': {ex.Message}");
        }
    }

    private static string NormalizeDirectoryPath(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool IsPathInsideOrEqual(string candidatePath, string parentDirectory)
    {
        var fullCandidate = NormalizeDirectoryPath(candidatePath);
        var fullParent = NormalizeDirectoryPath(parentDirectory);
        if (string.Equals(fullCandidate, fullParent, StringComparison.OrdinalIgnoreCase))
            return true;

        var parentWithSep = fullParent + Path.DirectorySeparatorChar;
        return fullCandidate.StartsWith(parentWithSep, StringComparison.OrdinalIgnoreCase);
    }

    private static OperationResult<WinPeAutonomousIsoBuildResult> Fail(
        OperationErrorCode code,
        string message,
        int? exitCode = null) =>
        OperationResults.Fail<WinPeAutonomousIsoBuildResult>(code, message, exitCode);
}
