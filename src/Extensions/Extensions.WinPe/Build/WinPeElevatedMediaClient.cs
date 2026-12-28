using System.ComponentModel;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;

namespace WinProvision.Extensions.WinPe.Build;

/// <summary>
/// Cliente usado pela interface (processo sem elevação) para gerar a mídia WinPE autônoma através do
/// worker elevado <c>winprovision.exe winpe generate</c>. Grava o pedido temporário em pasta do perfil
/// do usuário, calcula o SHA-256, dispara a elevação via <see cref="IElevationService"/>, lê os eventos
/// JSON por linha e SEMPRE apaga o arquivo de pedido ao final (pois pode conter senhas de proxy/SMB).
/// </summary>
public sealed class WinPeElevatedMediaClient : IWinPeAutonomousMediaClient
{
    public const string WinPeCommand = "winpe";
    public const string GenerateSubcommand = "generate";

    private readonly IElevationService _elevation;
    private readonly IProcessRunner _processRunner;
    private readonly Func<string?> _cliExecutableResolver;
    private readonly string _ipcDirectory;
    private readonly IWinPeBuildFileSystem _fileSystem;

    public WinPeElevatedMediaClient(
        IElevationService elevation,
        IProcessRunner processRunner,
        Func<string?> cliExecutableResolver,
        string ipcDirectory,
        IWinPeBuildFileSystem? fileSystem = null)
    {
        _elevation = elevation ?? throw new ArgumentNullException(nameof(elevation));
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _cliExecutableResolver = cliExecutableResolver ?? throw new ArgumentNullException(nameof(cliExecutableResolver));
        if (string.IsNullOrWhiteSpace(ipcDirectory))
            throw new ArgumentException("Informe a pasta de IPC no perfil do usuário.", nameof(ipcDirectory));

        _ipcDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ipcDirectory));
        _fileSystem = fileSystem ?? RealWinPeBuildFileSystem.Instance;
    }

    public async Task<OperationResult<WinPeAutonomousMediaGenerationResult>> GenerateAsync(
        WinPeAutonomousMediaGenerationRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var cliPath = _cliExecutableResolver();
        if (string.IsNullOrWhiteSpace(cliPath)
            || !Path.IsPathFullyQualified(cliPath)
            || !_fileSystem.FileExists(cliPath))
        {
            return OperationResults.Fail<WinPeAutonomousMediaGenerationResult>(
                OperationErrorCode.PackageNotFound,
                "O executável winprovision.exe não foi encontrado ao lado do aplicativo.");
        }

        if (_fileSystem.IsReparsePoint(_ipcDirectory))
        {
            return OperationResults.Fail<WinPeAutonomousMediaGenerationResult>(
                OperationErrorCode.InvalidArgument,
                $"A pasta temporária de IPC '{_ipcDirectory}' é um reparse point e foi recusada por segurança.");
        }

        var id = Guid.NewGuid().ToString("N");
        var requestPath = Path.Combine(_ipcDirectory, $"winpe-request-{id}.json");
        var cancelPath = Path.Combine(_ipcDirectory, $"winpe-cancel-{id}.flag");

        var requestBytes = WinPeWorkerProtocol.SerializeRequestToUtf8Bytes(request);
        var sha256Hex = WinPeWorkerProtocol.ComputeSha256Hex(requestBytes);

        _fileSystem.CreateDirectory(_ipcDirectory);

        try
        {
            await _fileSystem.WriteAllBytesAsync(requestPath, requestBytes, cancellationToken).ConfigureAwait(false);

            IReadOnlyList<string> workerArgs =
            [
                WinPeCommand,
                GenerateSubcommand,
                "--request", requestPath,
                "--request-sha256", sha256Hex,
                "--cancel-file", cancelPath,
            ];

            var prepared = await _elevation.PrepareAsync(cliPath, workerArgs, cancellationToken).ConfigureAwait(false);
            if (!prepared.IsSuccess || prepared.Value is null)
            {
                return new OperationResult<WinPeAutonomousMediaGenerationResult>(
                    OperationStatus.RequiresElevation,
                    default,
                    OperationErrorCode.ElevationRequired,
                    WinPeWorkerProtocol.SanitizeOutputText(prepared.Message, request) ?? "Permissão de administrador não concedida.");
            }

            var ready = false;
            var resultCount = 0;
            WinPeWorkerEvent? finalEvent = null;

            // O processo sem elevação não consegue encerrar o processo elevado diretamente;
            // sinaliza o cancelamento criando o arquivo observado pelo worker.
            using var cancelRegistration = cancellationToken.Register(() => TrySignalCancel(cancelPath));
            if (cancellationToken.IsCancellationRequested)
                TrySignalCancel(cancelPath);

            try
            {
                var run = await _processRunner.RunAsync(
                    new ProcessRunOptions(
                        FileName: prepared.Value.FileName,
                        Arguments: prepared.Value.Arguments,
                        OnStandardOutput: line =>
                        {
                            var ev = WinPeWorkerProtocol.TryParseEvent(line);
                            if (ev is null)
                                return;

                            switch (ev.Kind)
                            {
                                case WinPeWorkerEventKind.Ready:
                                    ready = true;
                                    break;
                                case WinPeWorkerEventKind.Progress when ev.Progress is not null:
                                    progress?.Report(ev.Progress);
                                    break;
                                case WinPeWorkerEventKind.Result:
                                    resultCount++;
                                    finalEvent = ev;
                                    break;
                            }
                        },
                        CloseStandardInput: true),
                    CancellationToken.None).ConfigureAwait(false);

                if (resultCount == 1 && finalEvent is not null)
                {
                    var status = finalEvent.Status ?? (finalEvent.Result is not null ? OperationStatus.Success : OperationStatus.Failed);
                    var errorCode = finalEvent.ErrorCode ?? (status == OperationStatus.Success ? OperationErrorCode.None : OperationErrorCode.Unknown);
                    var message = WinPeWorkerProtocol.SanitizeOutputText(finalEvent.Message, request);
                    return new OperationResult<WinPeAutonomousMediaGenerationResult>(
                        status,
                        finalEvent.Result,
                        errorCode,
                        message,
                        finalEvent.NativeExitCode);
                }

                if (!ready
                    && run.ExitCode == ElevatorCommandLine.ErrorExitCode
                    && ElevatorCommandLine.IsElevator(prepared.Value.FileName))
                {
                    return new OperationResult<WinPeAutonomousMediaGenerationResult>(
                        OperationStatus.RequiresElevation,
                        default,
                        OperationErrorCode.ElevationRequired,
                        "Permissão de administrador não concedida.");
                }

                if (cancellationToken.IsCancellationRequested)
                    return OperationResults.Cancelled<WinPeAutonomousMediaGenerationResult>("Geração da mídia WinPE cancelada.");

                if (!ready)
                {
                    return OperationResults.Fail<WinPeAutonomousMediaGenerationResult>(
                        OperationErrorCode.ProviderUnavailable,
                        $"O worker elevado WinPE não iniciou (código {run.ExitCode}).",
                        run.ExitCode);
                }

                return OperationResults.Fail<WinPeAutonomousMediaGenerationResult>(
                    OperationErrorCode.ProviderUnavailable,
                    "O worker elevado WinPE terminou sem devolver um resultado válido.",
                    run.ExitCode);
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
            {
                var safeMessage = WinPeWorkerProtocol.SanitizeOutputText(ex.Message, request) ?? "Erro ao executar o worker elevado WinPE.";
                return OperationResults.Fail<WinPeAutonomousMediaGenerationResult>(
                    OperationErrorCode.ProcessLaunchFailed,
                    $"Falha ao iniciar o worker elevado WinPE: {safeMessage}");
            }
        }
        finally
        {
            // Sempre remove o arquivo de pedido (pode conter senhas de proxy/SMB) e o marcador de cancelamento.
            TryDeleteFile(requestPath);
            TryDeleteFile(cancelPath);
        }
    }

    private void TrySignalCancel(string cancelPath)
    {
        try
        {
            _fileSystem.WriteAllBytesAsync(cancelPath, new byte[] { 1 }, CancellationToken.None)
                .GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Não foi possível gravar o sinal de cancelamento em '{cancelPath}': {ex.Message}");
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
            AppLog.Warn($"Não foi possível remover o arquivo temporário '{path}': {ex.Message}");
        }
    }
}
