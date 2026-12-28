using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Diagnostics;

namespace WinProvision.Extensions.WinPe;

/// <summary>Copia o ESD e o <c>autounattend.xml</c> para a pasta <c>media</c> antes de gerar a ISO.</summary>
public sealed class WinPeMediaStager : IWinPeMediaStager
{
    private const int BufferSize = 1 << 20;

    public async Task<OperationResult> StageAsync(
        WinPeWorkspace workspace,
        string imagePath,
        ReadOnlyMemory<byte> answerFile,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);

        if (answerFile.IsEmpty)
            return Invalid("O autounattend.xml está vazio.");
        if (!Directory.Exists(workspace.MediaPath))
            return Invalid("Diretório de trabalho do WinPE sem a pasta media.");
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath)
            || !imagePath.EndsWith(".esd", StringComparison.OrdinalIgnoreCase))
            return Invalid("Informe um arquivo .esd existente.");

        var image = Path.Combine(workspace.MediaPath, "sources", "install.esd");
        var answer = Path.Combine(workspace.MediaPath, "autounattend.xml");
        var succeeded = false;
        try
        {
            progress?.Report(new OperationProgress("winpe.media", 0, "Copiando a imagem do Windows para a mídia..."));
            Directory.CreateDirectory(Path.GetDirectoryName(image)!);

            await using (var source = new FileStream(
                imagePath, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var target = new FileStream(
                image, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous))
            {
                await source.CopyToAsync(target, BufferSize, cancellationToken).ConfigureAwait(false);
            }

            await File.WriteAllBytesAsync(answer, answerFile, cancellationToken).ConfigureAwait(false);
            succeeded = true;
            progress?.Report(new OperationProgress("winpe.media", 100, "Mídia preparada."));
            return OperationResult.Ok("Mídia preparada.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperationResult.Fail(OperationErrorCode.Unknown, $"Falha ao preparar a mídia: {ex.Message}");
        }
        finally
        {
            // Uma imagem pela metade na ISO só falharia já no PE, depois de particionar o disco.
            if (!succeeded)
            {
                TryDelete(image);
                TryDelete(answer);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Não foi possível remover '{path}': {ex.Message}");
        }
    }

    private static OperationResult Invalid(string message) =>
        OperationResult.Fail(OperationErrorCode.InvalidArgument, message);
}
