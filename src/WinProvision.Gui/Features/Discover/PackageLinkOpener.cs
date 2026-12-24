// Adaptado de UniGetUI.Avalonia.Infrastructure.PackageLinkHandler — Copyright (c) 2025 Martí Climent — MIT License.
// Origem: https://github.com/Devolutions/UniGetUI. Ver THIRD-PARTY-NOTICES.md (BLOCO-428).
using WinProvision.Contracts.Packages;
using WinProvision.Gui.Shared.Models;
using WinProvision.Orchestration;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.Discover;

/// <summary>Procura o pacote de um link nos gerenciadores deste computador. Não instala nada.</summary>
public sealed class PackageLinkOpener(MultiProviderOrchestrator orchestrator)
{
    /// <summary>A linha do pacote, ou o motivo de não abrir.</summary>
    public async Task<(PackageRow? Package, string? Problem)> FindAsync(PackageLink link, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(link);
        var enabled = orchestrator.EnabledProviderIds();
        string? manager = null;
        if (link.Manager is not null)
        {
            manager = enabled.FirstOrDefault(id => id.Equals(link.Manager, StringComparison.OrdinalIgnoreCase));
            if (manager is null)
            {
                return (null, string.Format(Localizer.T("{0} is disabled or unavailable. Enable it in Managers to open this package."),
                    ProviderDisplayNames.For(link.Manager.ToLowerInvariant())));
            }

            var details = await orchestrator.GetDetailsAsync(new PackageIdentity(manager, link.Id, link.Source), cancellationToken);
            if (details is { IsSuccess: true, Value: { } found } && found.Identity.PackageId.Equals(link.Id, StringComparison.OrdinalIgnoreCase))
                return (new PackageRow(new PackageIdentity(manager, found.Identity.PackageId, link.Source), found.Name, found.Version), null);
        }

        // As respostas chegam em qualquer ordem: sem gerenciador no link, vale o de maior prioridade.
        PackageSearchResult? best = null;
        await foreach (var batch in orchestrator.SearchStreamAsync(link.Id, 100, providerTimeout: null,
            cancellationToken: cancellationToken, providerFilter: manager is null ? null : [manager]))
        {
            var match = batch.Items.FirstOrDefault(item =>
                item.Identity.PackageId.Equals(link.Id, StringComparison.OrdinalIgnoreCase)
                && (link.Source is null || link.Source.Equals(item.Identity.Source, StringComparison.OrdinalIgnoreCase)));
            if (match is not null && (best is null || MultiProviderOrchestrator.SearchRank(match.Identity.ProviderId)
                < MultiProviderOrchestrator.SearchRank(best.Identity.ProviderId)))
                best = match;
            if (best is not null && (manager is not null || best.Identity.ProviderId.Equals(enabled[0], StringComparison.OrdinalIgnoreCase)))
                break;
        }

        if (best is not null)
            return (PackageRow.FromSearch(best), null);

        return (null, manager is null
            ? string.Format(Localizer.T("{0} was not found."), link.DisplayName)
            : string.Format(Localizer.T("{0} was not found in {1}."), link.DisplayName, ProviderDisplayNames.For(manager)));
    }
}
