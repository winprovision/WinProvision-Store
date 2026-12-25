using System.Diagnostics.CodeAnalysis;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Diagnostics;

namespace WinProvision.Platform.Leftovers;

/// <summary>
/// Limpeza em volta de uma desinstalação: foto antes, oferta depois e retomada quando o aplicativo fechou ou o Windows
/// precisa reiniciar. As sobras são um extra: uma falha aqui nunca impede nem desfaz a desinstalação.
/// </summary>
/// <param name="choose">Mostra a lista; nulo quando o usuário fechou sem decidir, vazio quando quis manter tudo.</param>
/// <param name="reportFailures">Avisa o que não pôde ser removido.</param>
[SuppressMessage("Design", "CA1001", Justification = "SemaphoreSlim sem AvailableWaitHandle não aloca recurso nativo.")]
public sealed class LeftoverCleanup(
    ILeftoverService service,
    Func<string, IReadOnlyList<Leftover>, Task<IReadOnlyList<Leftover>?>> choose,
    Func<IReadOnlyList<LeftoverRemoval>, Task> reportFailures)
{
    // Uma lista por vez: a retomada e uma desinstalação podem terminar juntas.
    private readonly SemaphoreSlim _dialog = new(1, 1);

    /// <summary>Antes de desinstalar: a foto já fica gravada, para sobreviver ao fechamento do aplicativo.</summary>
    public Task<PendingLeftover?> BeginAsync(string providerId, string packageId, string name, string? version) => TryAsync(async () =>
        service.Pending.Save(PendingLeftoverStore.KeyOf(providerId, packageId),
            await service.CaptureAsync(name, version).ConfigureAwait(false), uninstalled: false));

    /// <summary>
    /// Depois de desinstalar. Sem sucesso, a foto fica guardada: o desinstalador pode terminar sozinho mais tarde. Com
    /// reinício pendente a oferta espera o próximo boot, porque o Windows ainda vai apagar arquivos.
    /// </summary>
    public async Task CompleteAsync(PendingLeftover? entry, OperationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (entry is null || !result.IsSuccess)
            return;

        var afterReboot = result.Status == OperationStatus.NeedsReboot;
        entry = service.Pending.Save(entry.Key, entry.Snapshot, uninstalled: true, afterReboot);
        if (afterReboot)
            return;

        // Fora da fila das listas: um programa ainda terminando não segura a oferta dos outros.
        await TryAsync(async () =>
        {
            await service.WaitForUninstallerAsync(entry.Snapshot).ConfigureAwait(false);
            return entry;
        }).ConfigureAwait(false);
        await OfferAsync(entry).ConfigureAwait(false);
    }

    /// <summary>Oferece o que ficou de uma execução anterior.</summary>
    public async Task ResumeAsync()
    {
        var due = await TryAsync(() => Task.FromResult(service.Pending.Due().Where(service.CanResume).ToList())).ConfigureAwait(false);
        foreach (var entry in due ?? [])
            await OfferAsync(entry).ConfigureAwait(false);
    }

    private async Task OfferAsync(PendingLeftover entry)
    {
        await _dialog.WaitAsync().ConfigureAwait(false);
        try
        {
            if (await TryAsync(() => service.ScanAsync(entry.Snapshot)).ConfigureAwait(false) is not { } remaining)
                return;

            var chosen = remaining.Count == 0 ? [] : await choose(entry.Snapshot.Name, remaining).ConfigureAwait(false);
            if (chosen is null)
                return;

            if (chosen.Count == 0)
            {
                service.Pending.Remove(entry.Key);
                return;
            }

            if (await TryAsync(() => service.RemoveAsync(entry.Snapshot, chosen)).ConfigureAwait(false) is not { } removals)
                return;

            service.Pending.Settle(entry, removals);
            var failed = removals.Where(removal => !removal.Removed).ToList();
            foreach (var removal in failed)
                AppLog.Warn($"Sobras: não removido {removal.Item.Target}: {removal.Error}");
            if (failed.Count > 0)
                await reportFailures(failed).ConfigureAwait(false);
        }
        finally
        {
            _dialog.Release();
        }
    }

    private static async Task<T?> TryAsync<T>(Func<Task<T>> action) where T : class
    {
        try
        {
            return await Task.Run(action).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Sobras: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }
}
