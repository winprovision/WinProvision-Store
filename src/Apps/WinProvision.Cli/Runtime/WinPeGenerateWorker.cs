using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe;
using WinProvision.Extensions.WinPe.Build;

namespace WinProvision.Cli.Runtime;

/// <summary>
/// Worker elevado invocado por <c>winprovision winpe generate --request &lt;arquivo&gt; --request-sha256 &lt;hex&gt; --cancel-file &lt;arquivo&gt;</c>.
/// Lê os bytes do pedido uma única vez, valida o SHA-256 antes de desserializar, observa o arquivo de cancelamento
/// e emite eventos <c>Ready</c>, <c>Progress</c> e <c>Result</c> em JSON (uma linha por evento) na saída padrão,
/// nunca registrando senhas (proxy/SMB) em log nem na saída.
/// </summary>
public static class WinPeGenerateWorker
{
    private static readonly TimeSpan DefaultCancelPollInterval = TimeSpan.FromMilliseconds(150);

    public static async Task<int> RunAsync(
        IReadOnlyList<string> arguments,
        IWinPeAutonomousMediaGenerator generator,
        bool isElevated,
        TextWriter output,
        IWinPeBuildFileSystem? fileSystem = null,
        TimeSpan? cancelPollInterval = null,
        CancellationToken hostCancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(generator);
        ArgumentNullException.ThrowIfNull(output);

        var fs = fileSystem ?? RealWinPeBuildFileSystem.Instance;
        var pollInterval = cancelPollInterval ?? DefaultCancelPollInterval;

        var writeGate = new Lock();
        void Emit(WinPeWorkerEvent ev)
        {
            var line = WinPeWorkerProtocol.FormatEvent(ev);
            lock (writeGate)
            {
                output.WriteLine(line);
                output.Flush();
            }
        }

        void EmitFailure(
            OperationStatus status,
            OperationErrorCode errorCode,
            string message,
            WinPeAutonomousMediaGenerationRequest? req = null,
            int? nativeExitCode = null)
        {
            Emit(new WinPeWorkerEvent
            {
                Kind = WinPeWorkerEventKind.Result,
                Status = status,
                ErrorCode = errorCode,
                Message = WinPeWorkerProtocol.SanitizeOutputText(message, req),
                NativeExitCode = nativeExitCode,
            });
        }

        if (!isElevated)
        {
            EmitFailure(
                OperationStatus.RequiresElevation,
                OperationErrorCode.ElevationRequired,
                "O worker 'winprovision winpe generate' exige privilégios de administrador.");
            return 2;
        }

        if (!TryParseArguments(arguments, out var requestPath, out var requestSha256, out var cancelFilePath, out var parseError))
        {
            EmitFailure(OperationStatus.Failed, OperationErrorCode.InvalidArgument, parseError!);
            return 2;
        }

        if (!Path.IsPathFullyQualified(requestPath) || !fs.FileExists(requestPath))
        {
            EmitFailure(
                OperationStatus.Failed,
                OperationErrorCode.PackageNotFound,
                $"Arquivo de pedido não encontrado em '{requestPath}'.");
            return 2;
        }

        if (fs.GetFileLength(requestPath) > WinPeWorkerProtocol.MaxRequestBytes)
        {
            EmitFailure(
                OperationStatus.Failed,
                OperationErrorCode.InvalidArgument,
                "O arquivo de pedido excede o tamanho máximo permitido.");
            return 2;
        }

        // Lê os bytes do pedido uma única vez, valida o SHA-256 e só então desserializa.
        byte[] requestBytes;
        try
        {
            requestBytes = await fs.ReadAllBytesAsync(requestPath, hostCancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            EmitFailure(OperationStatus.Failed, OperationErrorCode.Unknown, $"Não foi possível ler o arquivo de pedido: {ex.Message}");
            return 2;
        }

        var parsed = WinPeWorkerProtocol.VerifyAndDeserializeRequest(requestBytes, requestSha256);
        if (!parsed.IsSuccess || parsed.Value is null)
        {
            EmitFailure(parsed.Status, parsed.ErrorCode, parsed.Message ?? "Pedido inválido.");
            return 2;
        }

        var request = parsed.Value;

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(hostCancellationToken);
        using var watcherStopCts = new CancellationTokenSource();

        if (fs.FileExists(cancelFilePath))
            linkedCts.Cancel();

        var cancelWatcherTask = WatchCancelFileAsync(fs, cancelFilePath, pollInterval, linkedCts, watcherStopCts.Token);

        try
        {
            Emit(new WinPeWorkerEvent { Kind = WinPeWorkerEventKind.Ready });

            var progress = new RelayProgress(value =>
            {
                var safeProgress = value with
                {
                    Message = WinPeWorkerProtocol.SanitizeOutputText(value.Message, request),
                };
                Emit(new WinPeWorkerEvent
                {
                    Kind = WinPeWorkerEventKind.Progress,
                    Progress = safeProgress,
                });
            });

            OperationResult<WinPeAutonomousMediaGenerationResult> result;
            try
            {
                result = await generator.GenerateAsync(request, progress, linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (linkedCts.IsCancellationRequested)
            {
                result = OperationResults.Cancelled<WinPeAutonomousMediaGenerationResult>("Geração da mídia WinPE cancelada.");
            }
            catch (Exception ex)
            {
                result = OperationResults.Fail<WinPeAutonomousMediaGenerationResult>(
                    OperationErrorCode.Unknown,
                    WinPeWorkerProtocol.SanitizeOutputText(ex.Message, request) ?? "Erro inesperado na geração da mídia WinPE.");
            }

            var safeResult = result.Value is null
                ? null
                : result.Value with
                {
                    Warnings = result.Value.Warnings
                        .Select(w => WinPeWorkerProtocol.SanitizeOutputText(w, request) ?? string.Empty)
                        .ToList(),
                };

            Emit(new WinPeWorkerEvent
            {
                Kind = WinPeWorkerEventKind.Result,
                Status = result.Status,
                ErrorCode = result.ErrorCode,
                Message = WinPeWorkerProtocol.SanitizeOutputText(result.Message, request),
                NativeExitCode = result.NativeExitCode,
                Result = safeResult,
            });
            return 0;
        }
        finally
        {
            watcherStopCts.Cancel();
            try
            {
                await cancelWatcherTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Encerramento normal do observador de cancelamento.
            }
        }
    }

    private static async Task WatchCancelFileAsync(
        IWinPeBuildFileSystem fileSystem,
        string cancelFilePath,
        TimeSpan pollInterval,
        CancellationTokenSource targetCts,
        CancellationToken stopToken)
    {
        while (!stopToken.IsCancellationRequested && !targetCts.IsCancellationRequested)
        {
            try
            {
                if (fileSystem.FileExists(cancelFilePath))
                {
                    targetCts.Cancel();
                    return;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Continua observando na próxima iteração.
            }

            await Task.Delay(pollInterval, stopToken).ConfigureAwait(false);
        }
    }

    internal static bool TryParseArguments(
        IReadOnlyList<string> args,
        out string requestPath,
        out string requestSha256,
        out string cancelFilePath,
        out string? error)
    {
        requestPath = string.Empty;
        requestSha256 = string.Empty;
        cancelFilePath = string.Empty;
        error = null;

        for (var i = 0; i < args.Count; i++)
        {
            var token = args[i];
            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                error = $"Argumento posicional inesperado: '{token}'.";
                return false;
            }

            var body = token[2..];
            string? value = null;
            var eq = body.IndexOf('=', StringComparison.Ordinal);
            if (eq >= 0)
            {
                value = body[(eq + 1)..];
                body = body[..eq];
            }
            else if (i + 1 < args.Count)
            {
                value = args[++i];
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                error = $"A opção --{body} exige um valor.";
                return false;
            }

            switch (body)
            {
                case "request":
                    requestPath = value;
                    break;
                case "request-sha256":
                    requestSha256 = value;
                    break;
                case "cancel-file":
                    cancelFilePath = value;
                    break;
                default:
                    error = $"Opção desconhecida para 'winpe generate': --{body}.";
                    return false;
            }
        }

        if (string.IsNullOrWhiteSpace(requestPath))
        {
            error = "'winpe generate' exige --request <arquivo>.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(requestSha256))
        {
            error = "'winpe generate' exige --request-sha256 <hex>.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(cancelFilePath))
        {
            error = "'winpe generate' exige --cancel-file <arquivo>.";
            return false;
        }

        return true;
    }

    private sealed class RelayProgress(Action<OperationProgress> handler) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => handler(value);
    }
}
