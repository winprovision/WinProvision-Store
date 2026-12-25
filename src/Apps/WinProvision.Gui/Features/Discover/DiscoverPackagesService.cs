// Serviço da página Descobrir (BLOCO-32c): busca e instalação pelo MultiProviderOrchestrator, com o cache de ícones.
// Mantém a página sem conhecer provedores: ela só recebe linhas (PackageRow) e resultados de instalação.
using System.Runtime.CompilerServices;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Gui.Shared.Models;
using WinProvision.Orchestration;
using WinProvision.Platform.Localization;
using WinProvision.Platform.Icons;

namespace WinProvision.Gui.Features.Discover;


public sealed class DiscoverPackagesService(MultiProviderOrchestrator orchestrator, BoundedIconCache iconCache)
{
    /// <summary>
    /// Limite de resultados por provedor. Era 25, e cortava a lista antes do filtro de texto da página:
    /// a busca "chrome" devolvia 69 itens, mas só 10 passavam no filtro. Usa o máximo aceito pelos provedores
    /// (WinGet, Microsoft Store e Chocolatey: 1000), como o UniGetUI, que lista todos os resultados.
    /// </summary>
    public const int SearchLimit = 1000;

    /// <summary>Provedores habilitados, na ordem de prioridade da busca.</summary>
    public IReadOnlyList<string> GetAvailableProviders() => orchestrator.EnabledProviderIds();

    /// <summary>Filtro de provedores da busca. Nulo consulta todos os habilitados; conjunto vazio não consulta nenhum.</summary>
    public IReadOnlyCollection<string>? SelectedProviders { get; set; }

    /// <summary>
    /// Busca em todos os provedores ao mesmo tempo e entrega a lista acumulada a cada resposta, sempre na ordem de
    /// relevância (WinGet, Microsoft Store, Chocolatey...), seja qual for o primeiro a responder.
    /// Consulta vazia não chama provedor nenhum.
    /// Só lança quando nenhum provedor devolveu resultados e algum falhou.
    /// </summary>
    public async IAsyncEnumerable<IReadOnlyList<PackageRow>> SearchStreamAsync(
        string query,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var text = (query ?? "").Trim();
        if (text.Length == 0)
            yield break;

        var rows = new List<PackageRow>();
        ProviderFailure? failure = null;
        await foreach (var batch in orchestrator.SearchStreamAsync(
            text, SearchLimit, providerTimeout: null, cancellationToken: cancellationToken, providerFilter: SelectedProviders))
        {
            failure ??= batch.Failures.Count > 0 ? batch.Failures[0] : null;
            if (batch.Items.Count == 0)
                continue;

            rows.AddRange(batch.Items.Select(ToRow));
            yield return rows.OrderBy(row => MultiProviderOrchestrator.SearchRank(row.Identity.ProviderId)).ToList();
        }

        if (rows.Count == 0 && failure is not null)
            throw new InvalidOperationException(
                string.Format(System.Globalization.CultureInfo.InvariantCulture, Localizer.T("Search failed in '{0}': {1}"), failure.ProviderId, failure.Result.Message ?? failure.Result.ErrorCode.ToString()));
    }

    /// <summary>A mesma busca, devolvendo só a lista final.</summary>
    public async Task<IReadOnlyList<PackageRow>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        IReadOnlyList<PackageRow> rows = [];
        await foreach (var batch in SearchStreamAsync(query, cancellationToken))
            rows = batch;

        return rows;
    }

    /// <summary>Instala uma linha com as opções escolhidas no diálogo (BLOCO-34).</summary>
    public async Task<PackageOperationOutcome> InstallAsync(
        PackageRow package,
        InstallOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(options);

        var result = await orchestrator.InstallAsync(options.ToInstallRequest(package), null, cancellationToken,
            new OperationDescription(package.Name, VersionAfter: options.Version ?? package.Version));
        return new PackageOperationOutcome(package, result);
    }

    /// <summary>
    /// Põe as linhas na fila, com as opções salvas de cada uma ajustadas por <paramref name="change"/>. Uma falha não
    /// interrompe as demais; cada resultado é devolvido.
    /// </summary>
    public Task<IReadOnlyList<PackageOperationOutcome>> InstallAsync(
        List<PackageRow> packages,
        CancellationToken cancellationToken,
        Func<InstallOptions, InstallOptions>? change = null)
    {
        ArgumentNullException.ThrowIfNull(packages);
        return PackageBatch.RunAsync(packages, package =>
        {
            var options = InstallOptionsStore.Load(package);
            if (change is not null)
                options = change(options);
            return orchestrator.InstallAsync(options.ToInstallRequest(package), null, cancellationToken,
                new OperationDescription(package.Name, VersionAfter: options.Version ?? package.Version));
        });
    }

    /// <summary>Se o pacote só instala com a janela do próprio instalador.</summary>
    public Task<bool> RequiresInteractiveAsync(PackageIdentity identity, CancellationToken cancellationToken) =>
        orchestrator.RequiresInteractiveAsync(identity, cancellationToken);

    /// <summary>Baixa o instalador do pacote para a pasta escolhida.</summary>
    public Task<WinProvision.Contracts.Operations.OperationResult> DownloadInstallerAsync(
        WinProvision.Contracts.Packages.PackageIdentity identity, string directory, CancellationToken cancellationToken) =>
        orchestrator.DownloadInstallerAsync(identity, directory, cancellationToken);

    /// <summary>Metadados completos do pacote (GetDetailsAsync do provedor), para a janela de detalhes.</summary>
    public Task<OperationResult<PackageDetails>> GetDetailsAsync(PackageIdentity identity, CancellationToken cancellationToken) =>
        orchestrator.GetDetailsAsync(identity, cancellationToken);

    private PackageRow ToRow(PackageSearchResult result)
    {
        var row = PackageRow.FromSearch(result);
        row.IconPath = iconCache.TryGetPath(row.RowKey);
        return row;
    }
}
