using System.Globalization;
using WinProvision.Contracts.Operations;

namespace WinProvision.Extensions.WinPe.Agent;

/// <summary>Copia os registros do agente para um volume escolhido; o <c>X:\</c> do WinPE some no reinício.</summary>
public static class WinPeLogExport
{
    /// <summary>Copia o texto, o JSONL e o <c>dism.log</c> que existirem e devolve a pasta de destino.</summary>
    public static OperationResult<string> Copy(string textLogPath, string? dismLogPath, string targetRoot, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(textLogPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetRoot);

        var destination = Path.Combine(
            targetRoot, "WinProvision", "Logs", now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        try
        {
            string?[] sources = [textLogPath, Path.ChangeExtension(textLogPath, ".jsonl"), dismLogPath];
            var existing = sources.Where(File.Exists).ToList();
            if (existing.Count == 0)
                return OperationResults.Fail<string>(OperationErrorCode.PackageNotFound, "Não há registro para copiar.");

            Directory.CreateDirectory(destination);
            foreach (var source in existing)
                File.Copy(source!, Path.Combine(destination, Path.GetFileName(source!)), overwrite: true);

            return OperationResults.Ok(destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperationResults.Fail<string>(OperationErrorCode.Unknown, $"Não foi possível salvar o registro: {ex.Message}");
        }
    }
}
