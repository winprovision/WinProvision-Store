using System.Text;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;

namespace WinProvision.Extensions.WinPe;

/// <summary>
/// Monta o <c>boot.wim</c> com o DISM do ADK, copia <c>pe.cmd</c> e <c>startnet.cmd</c> e desmonta gravando.
/// </summary>
/// <remarks>
/// Os processos não recebem o token de cancelamento: interromper o DISM no meio deixa a imagem presa na montagem.
/// O cancelamento é observado entre as etapas.
/// </remarks>
public sealed class WinPeImageCustomizer : IWinPeImageCustomizer
{
    private static readonly byte[] StartNet = Encoding.ASCII.GetBytes("wpeinit\r\ncall X:\\pe.cmd\r\n");
    private static readonly TimeSpan StepTimeout = TimeSpan.FromMinutes(15);

    private readonly IProcessRunner _runner;
    private readonly IElevationService _elevation;

    public WinPeImageCustomizer(IProcessRunner runner, IElevationService elevation)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _elevation = elevation ?? throw new ArgumentNullException(nameof(elevation));
    }

    public async Task<OperationResult> CustomizeAsync(
        WinPeEnvironmentStatus status,
        WinPeWorkspace workspace,
        ReadOnlyMemory<byte> peScript,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(workspace);

        var dism = status.DeploymentTools.Path;
        if (!status.IsReady || string.IsNullOrWhiteSpace(dism))
            return Invalid(status.Message ?? "O ambiente ADK/WinPE não está pronto.");
        if (peScript.IsEmpty)
            return Invalid("O pe.cmd está vazio.");
        if (!WinPeCommandPath.IsSafe(workspace.Root) || !File.Exists(workspace.BootWimPath))
            return Invalid("Diretório de trabalho do WinPE inválido ou sem boot.wim.");

        var mount = Path.Combine(workspace.Root, "mount");
        if (Directory.Exists(mount) && Directory.EnumerateFileSystemEntries(mount).Any())
            return Invalid($"'{mount}' não está vazio; há uma montagem anterior pendente.");

        var staging = Path.Combine(workspace.Root, "staging");
        Directory.CreateDirectory(mount);
        Directory.CreateDirectory(staging);
        var scriptSource = Path.Combine(staging, "pe.cmd");
        var startNetSource = Path.Combine(staging, "startnet.cmd");
        await File.WriteAllBytesAsync(scriptSource, peScript, cancellationToken).ConfigureAwait(false);
        await File.WriteAllBytesAsync(startNetSource, StartNet, cancellationToken).ConfigureAwait(false);

        var committed = false;
        var mountAttempted = false;
        try
        {
            progress?.Report(new OperationProgress("winpe.mount", 0, "Montando o boot.wim..."));
            cancellationToken.ThrowIfCancellationRequested();
            mountAttempted = true;
            var result = await RunAsync(dism,
                ["/English", "/Mount-Image", $"/ImageFile:{workspace.BootWimPath}", "/Index:1", $"/MountDir:{mount}"])
                .ConfigureAwait(false);
            if (!result.IsSuccess)
                return result;

            progress?.Report(new OperationProgress("winpe.inject", 40, "Copiando o script para a imagem..."));
            (string Source, string Target)[] copies =
            [
                (scriptSource, Path.Combine(mount, "pe.cmd")),
                (startNetSource, Path.Combine(mount, "Windows", "System32", "startnet.cmd")),
            ];
            var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            foreach (var (source, target) in copies)
            {
                cancellationToken.ThrowIfCancellationRequested();
                result = await RunAsync(cmd, ["/d", "/s", "/c", "copy", "/y", source, target]).ConfigureAwait(false);
                if (!result.IsSuccess)
                    return result;
            }

            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new OperationProgress("winpe.commit", 60, "Gravando o boot.wim..."));
            result = await RunAsync(dism, ["/English", "/Unmount-Image", $"/MountDir:{mount}", "/Commit"])
                .ConfigureAwait(false);
            if (!result.IsSuccess)
                return result;

            committed = true;
            progress?.Report(new OperationProgress("winpe.commit", 100, "boot.wim personalizado."));
            return OperationResult.Ok("boot.wim personalizado.");
        }
        finally
        {
            if (mountAttempted && !committed)
            {
                var discard = await RunAsync(dism, ["/English", "/Unmount-Image", $"/MountDir:{mount}", "/Discard"])
                    .ConfigureAwait(false);
                // A falha original é a que volta ao chamador; a sobra fica registrada e barra a próxima tentativa.
                if (!discard.IsSuccess)
                    AppLog.Warn($"Não foi possível descartar a montagem em '{mount}': {discard.Message}");
            }

            TryDelete(staging);
        }
    }

    private async Task<OperationResult> RunAsync(string fileName, IReadOnlyList<string> arguments)
    {
        var command = await _elevation.PrepareAsync(fileName, arguments, CancellationToken.None).ConfigureAwait(false);
        if (!command.IsSuccess || command.Value is null)
            return new OperationResult(command.Status, command.ErrorCode, command.Message);

        var run = await _runner.RunAsync(
            new ProcessRunOptions(command.Value.FileName, command.Value.Arguments, Timeout: StepTimeout, CloseStandardInput: true),
            CancellationToken.None).ConfigureAwait(false);

        if (run.TimedOut)
            return OperationResult.Fail(OperationErrorCode.Timeout, $"'{Path.GetFileName(fileName)}' excedeu o tempo limite.");

        if (run.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(run.StandardError) ? run.StandardOutput : run.StandardError;
            return OperationResult.Fail(
                OperationErrorCode.ProcessNonZeroExit,
                $"'{Path.GetFileName(fileName)}' falhou: {detail.Trim()}",
                run.ExitCode);
        }

        return OperationResult.Ok();
    }

    private static void TryDelete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Não foi possível remover '{directory}': {ex.Message}");
        }
    }

    private static OperationResult Invalid(string message) =>
        OperationResult.Fail(OperationErrorCode.InvalidArgument, message);
}
