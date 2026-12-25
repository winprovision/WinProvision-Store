using WinProvision.Contracts.Operations;

namespace WinProvision.Cli.Output;

/// <summary>Um pacote na fila de <see cref="CliOperationReport"/>.</summary>
public sealed record CliOperationTarget(string Id, string? Version, string? Available);

/// <summary>
/// Saída humana de instalar, atualizar e desinstalar: uma linha por pacote, escrita antes da operação (para mostrar o
/// que está em andamento) e completada com o resultado, e um resumo no fim. Texto puro, sem ANSI.
/// </summary>
public sealed class CliOperationReport(TextWriter output, IReadOnlyList<CliOperationTarget> targets)
{
    private readonly int idWidth = targets.Count == 0 ? 0 : targets.Max(target => target.Id.Length);
    private readonly int versionWidth = targets.Count == 0 ? 0 : targets.Max(target => Versions(target).Length);
    private int position;

    public void Begin(CliOperationTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        var line = $"[{++position}/{targets.Count}] {target.Id.PadRight(idWidth)}";
        if (versionWidth > 0)
            line += $"  {Versions(target).PadRight(versionWidth)}";

        output.Write(line + " ");
        output.Flush();
    }

    public void End(OperationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        output.WriteLine(Tag(result));
    }

    /// <summary>Fecha a linha aberta quando a operação não devolve resultado (cancelamento).</summary>
    public void Abort() => output.WriteLine("[CANCELADO]");

    public static string Summary(string counts, int exitCode) => $"Resumo: {counts} · Exit code: {exitCode}";

    public static string Count(int quantity, string singular, string plural) =>
        $"{quantity} {(quantity == 1 ? singular : plural)}";

    public static string Versions(CliOperationTarget target) => Versions(target, CliSymbols.Unicode);

    public static string Versions(CliOperationTarget target, CliSymbols symbols)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(symbols);

        if (string.IsNullOrEmpty(target.Available))
            return target.Version ?? string.Empty;

        return string.IsNullOrEmpty(target.Version) ? target.Available : $"{target.Version} {symbols.Arrow} {target.Available}";
    }

    private static string Tag(OperationResult result) => result.Status switch
    {
        OperationStatus.NeedsReboot => "[REINICIAR]",
        OperationStatus.Cancelled => "[CANCELADO]",
        _ => result.IsSuccess ? "[OK]" : "[FALHA]",
    };
}
