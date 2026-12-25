using WinProvision.Contracts.Operations;

namespace WinProvision.Cli.Output;

/// <summary>Um pacote na fila de <see cref="CliOperationReport"/>.</summary>
public sealed record CliOperationTarget(string Id, string? Version, string? Available);

/// <summary>
/// Saída humana fixa de instalar, atualizar e desinstalar: cada pacote ganha uma linha completa somente depois
/// de terminar, para não conflitar com a linha animada de progresso no stderr.
/// </summary>
public sealed class CliOperationReport(CliWriter writer, IReadOnlyList<CliOperationTarget> targets)
{
    private readonly int idWidth = targets.Count == 0 ? 0 : targets.Max(target => target.Id.Length);
    private readonly int versionWidth = targets.Count == 0 ? 0 : targets.Max(target => Versions(target, writer.OutSymbols).Length);

    public string? ProgressLabel(int index, CliOperationTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return targets.Count > 1 ? $"{index + 1} de {targets.Count}  {target.Id}" : target.Id;
    }

    public void Complete(CliOperationTarget target, OperationResult result)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(result);

        var line = FormatColumns(target);
        if (result.Status == OperationStatus.NeedsReboot)
        {
            writer.Success($"{line}  (reiniciar)");
            return;
        }

        if (result.Status == OperationStatus.Cancelled)
        {
            writer.FailedItem($"{line}  Cancelado");
            return;
        }

        if (result.IsSuccess)
            writer.Success(line);
        else
            writer.FailedItem($"{line}  Falhou");
    }

    /// <summary>Escreve a linha fixa quando a operação não devolve resultado (cancelamento).</summary>
    public void Abort(CliOperationTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        writer.FailedItem($"{FormatColumns(target)}  Cancelado");
    }

    private string FormatColumns(CliOperationTarget target)
    {
        var id = target.Id.PadRight(idWidth);
        if (versionWidth == 0)
            return id.TrimEnd();

        var versions = Versions(target, writer.OutSymbols).PadRight(versionWidth);
        return $"{id}   {versions}".TrimEnd();
    }

    public static string Versions(CliOperationTarget target) => Versions(target, CliSymbols.Unicode);

    public static string Versions(CliOperationTarget target, CliSymbols symbols)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(symbols);

        if (string.IsNullOrEmpty(target.Available))
            return target.Version ?? string.Empty;

        return string.IsNullOrEmpty(target.Version) ? target.Available : $"{target.Version} {symbols.Arrow} {target.Available}";
    }
}
