using WinProvision.Gui.Shared.Models;
using WinProvision.Platform.Leftovers;

namespace WinProvision.Gui.Shared;

/// <summary>O mesmo fluxo de sobras em toda página que desinstala.</summary>
public static class LeftoverCleanupExtensions
{
    /// <param name="cleanup">Nulo desliga a procura por sobras.</param>
    /// <param name="finish">Atualiza a página e avisa falhas; roda antes de oferecer as sobras.</param>
    public static async Task UninstallAsync(this LeftoverCleanup? cleanup, IReadOnlyList<PackageRow> rows,
        Func<Task<IReadOnlyList<PackageOperationOutcome>>> uninstall, Func<IReadOnlyList<PackageOperationOutcome>, Task> finish)
    {
        // A foto é tirada antes: depois o registro já não diz onde o programa estava.
        var pending = new Dictionary<string, PendingLeftover?>(StringComparer.Ordinal);
        if (cleanup is not null)
        {
            foreach (var row in rows)
                pending[row.RowKey] = await cleanup.BeginAsync(row.Identity.ProviderId, row.Id, row.Name, row.Version);
        }

        var outcomes = await uninstall();
        await finish(outcomes);

        if (cleanup is null)
            return;

        // Juntos: cada um espera o próprio desinstalador, e as listas aparecem uma por vez.
        await Task.WhenAll(outcomes.Select(outcome =>
            cleanup.CompleteAsync(pending.GetValueOrDefault(outcome.Package.RowKey), outcome.Result)));
    }
}
