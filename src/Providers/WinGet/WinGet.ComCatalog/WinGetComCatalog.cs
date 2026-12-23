// Consultas pela API COM, no modelo do NativeWinGetHelper do UniGetUI (MIT, Copyright (c) Martí Climent).
using Microsoft.Management.Deployment;
using WinProvision.Contracts.Packages;
using WinProvision.Providers.WinGet.Interop.Com;

namespace WinProvision.Providers.WinGet.ComCatalog;

/// <summary>Consultas do WinGet que a API COM atende. Falhas saem como exceção: o orquestrador decide o fallback.</summary>
public interface IWinGetComCatalog
{
    Task<IReadOnlyList<PackageSearchResult>> SearchAsync(string query, int limit, CancellationToken cancellationToken);
    Task<IReadOnlyList<InstalledPackage>> ListInstalledAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<InstalledPackage>> ListUpgradesAsync(bool includeUnknown, CancellationToken cancellationToken);
}

/// <summary>Busca, instalados e atualizações. Somente leitura.</summary>
public sealed class WinGetComCatalog : IWinGetComCatalog
{
    private const string ProviderId = "winget";

    private readonly IWinGetComFactory _factory;

    public WinGetComCatalog(IWinGetComFactory factory) =>
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    public Task<IReadOnlyList<PackageSearchResult>> SearchAsync(string query, int limit, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<PackageSearchResult>>(async () =>
        {
            var (_, catalog) = await WinGetComSession.ConnectAsync(_factory, null,
                CompositeSearchBehavior.RemotePackagesFromAllCatalogs, cancellationToken).ConfigureAwait(false);
            var filter = _factory.CreatePackageMatchFilter();
            filter.Field = PackageMatchField.CatalogDefault;
            filter.Option = PackageFieldMatchOption.ContainsCaseInsensitive;
            filter.Value = query;
            var options = _factory.CreateFindPackagesOptions();
            options.Selectors.Add(filter);
            options.ResultLimit = (uint)limit;

            var results = new List<PackageSearchResult>();
            foreach (var package in await FindAsync(catalog, options, cancellationToken).ConfigureAwait(false))
            {
                var version = package.DefaultInstallVersion;
                if (version is null)
                    continue;

                results.Add(new PackageSearchResult(
                    new PackageIdentity(ProviderId, package.Id, version.PackageCatalog.Info.Name),
                    package.Name, version.Version, NullIfEmpty(version.Publisher)));
            }

            return results;
        }, cancellationToken);

    public Task<IReadOnlyList<InstalledPackage>> ListInstalledAsync(CancellationToken cancellationToken) =>
        Task.Run(() => LocalAsync(upgradesOnly: false, includeUnknown: true, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<InstalledPackage>> ListUpgradesAsync(bool includeUnknown, CancellationToken cancellationToken) =>
        Task.Run(() => LocalAsync(upgradesOnly: true, includeUnknown, cancellationToken), cancellationToken);

    private async Task<IReadOnlyList<InstalledPackage>> LocalAsync(bool upgradesOnly, bool includeUnknown, CancellationToken cancellationToken)
    {
        var (_, catalog) = await WinGetComSession.ConnectAsync(_factory, null,
            CompositeSearchBehavior.LocalCatalogs, cancellationToken).ConfigureAwait(false);
        var results = new List<InstalledPackage>();
        foreach (var package in await FindAsync(catalog, _factory.CreateFindPackagesOptions(), cancellationToken).ConfigureAwait(false))
        {
            var installed = package.InstalledVersion?.Version ?? string.Empty;
            var available = package.IsUpdateAvailable ? package.DefaultInstallVersion?.Version : null;
            if (upgradesOnly && (available is null || (!includeUnknown && installed.Equals("Unknown", StringComparison.OrdinalIgnoreCase))))
                continue;

            results.Add(new InstalledPackage(
                new PackageIdentity(ProviderId, package.Id, NullIfEmpty(package.DefaultInstallVersion?.PackageCatalog.Info.Name)),
                package.Name, installed, available));
        }

        return results;
    }

    private static async Task<List<CatalogPackage>> FindAsync(PackageCatalog catalog, FindPackagesOptions options, CancellationToken cancellationToken)
    {
        var found = await catalog.FindPackagesAsync(options).AsTask(cancellationToken).ConfigureAwait(false);
        if (found.Status != FindPackagesResultStatus.Ok)
            throw new InvalidOperationException($"A consulta COM do WinGet falhou ({found.Status}).");

        return WinGetComSession.Copy(found.Matches).Select(match => match.CatalogPackage).ToList();
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
