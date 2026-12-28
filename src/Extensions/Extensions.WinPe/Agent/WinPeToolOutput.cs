using WinProvision.Core.Process;

namespace WinProvision.Extensions.WinPe.Agent;

/// <summary>
/// Reduz a saída de uma ferramenta que falhou ao que cabe numa mensagem: as últimas linhas úteis,
/// sem barras de progresso nem cabeçalho. A saída completa do DISM fica no <c>dism.log</c>.
/// </summary>
public static class WinPeToolOutput
{
    private const int MaxLines = 3;
    private const int MaxLength = 300;

    public static string Summarize(ProcessRunResult run)
    {
        ArgumentNullException.ThrowIfNull(run);

        var raw = string.IsNullOrWhiteSpace(run.StandardError) ? run.StandardOutput : run.StandardError;
        var lines = (raw ?? string.Empty)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(IsRelevant)
            .TakeLast(MaxLines);

        var summary = string.Join(' ', lines);
        if (summary.Length == 0)
            return "sem detalhes na saída.";

        return summary.Length <= MaxLength ? summary : string.Concat(summary.AsSpan(0, MaxLength), "...");
    }

    private static bool IsRelevant(string line) =>
        !(line.StartsWith('[') && line.Contains('%'))
        && !line.StartsWith("Deployment Image Servicing", StringComparison.OrdinalIgnoreCase)
        && !line.StartsWith("Version:", StringComparison.OrdinalIgnoreCase)
        && !line.StartsWith("Image Version:", StringComparison.OrdinalIgnoreCase)
        && !line.StartsWith("Applying image", StringComparison.OrdinalIgnoreCase)
        && !line.StartsWith("The DISM log file", StringComparison.OrdinalIgnoreCase);
}
