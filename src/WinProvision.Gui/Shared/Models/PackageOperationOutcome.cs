using WinProvision.Contracts.Operations;

namespace WinProvision.Gui.Shared.Models;

/// <summary>Resultado de uma operação sobre uma linha (instalar, atualizar ou desinstalar), na ordem de execução.</summary>
public sealed record PackageOperationOutcome(PackageRow Package, OperationResult Result)
{
    /// <summary>Cancelar foi escolha do usuário: não é uma falha a avisar.</summary>
    public bool IsFailure => !Result.IsSuccess && Result.Status != OperationStatus.Cancelled;
}

/// <summary>Pede a seleção inteira de uma vez: a ordem, o paralelismo e o cancelamento ficam com a fila do orquestrador.</summary>
public static class PackageBatch
{
    /// <summary>Os resultados voltam na ordem de <paramref name="rows"/>.</summary>
    public static async Task<IReadOnlyList<PackageOperationOutcome>> RunAsync(
        IEnumerable<PackageRow> rows, Func<PackageRow, Task<OperationResult>> operation) =>
        await Task.WhenAll(rows.Select(async row => new PackageOperationOutcome(row, await operation(row))));

    /// <summary>Marca a linha "em andamento" quando a operação sai da fila, na thread de quem chamou.</summary>
    public static Action MarkProcessing(PackageRow row)
    {
        var context = SynchronizationContext.Current;
        void Mark() => row.State = PackageRowState.Processing;
        return () =>
        {
            if (context is null)
                Mark();
            else
                context.Post(_ => Mark(), null);
        };
    }
}
