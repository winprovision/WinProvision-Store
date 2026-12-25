// Consultas pela API COM, no modelo do NativeWinGetHelper do UniGetUI (MIT, Copyright (c) Martí Climent).
using Microsoft.Management.Deployment;
using WinProvision.Contracts.Packages;
using WinProvision.Core.Concurrency;
using WinProvision.Providers.WinGet.Interop.Com;

namespace WinProvision.Providers.WinGet.ComCatalog;

/// <summary>Consultas do WinGet que a API COM atende. Falhas saem como exceção: o orquestrador decide o fallback.</summary>
public interface IWinGetComCatalog
{
    /// <summary>O que o manifesto diz sobre administrador; vazio quando não há instalador aplicável.</summary>
    Task<IReadOnlyList<InstallerTraits>> GetInstallerTraitsAsync(string packageId, string? version, PackageScope scope,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<PackageSearchResult>> SearchAsync(string query, int limit, CancellationToken cancellationToken);
    Task<IReadOnlyList<InstalledPackage>> ListInstalledAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<InstalledPackage>> ListUpgradesAsync(bool includeUnknown, CancellationToken cancellationToken);

    /// <summary>Depois de instalar, atualizar ou remover: a listagem em andamento pode já não valer.</summary>
    void ForgetRunningListing() { }
}

/// <summary>Busca, instalados e atualizações. Somente leitura.</summary>
public sealed class WinGetComCatalog : IWinGetComCatalog
{
    private const string ProviderId = "winget";

    private readonly IWinGetComFactory _factory;
    private readonly RunningQuery<IReadOnlyList<InstalledPackage>> _local = new();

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
                GC.KeepAlive(version);
            }

            return results;
        }, cancellationToken);

    public Task<IReadOnlyList<InstallerTraits>> GetInstallerTraitsAsync(string packageId, string? version, PackageScope scope,
        CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<InstallerTraits>>(async () =>
        {
            var (_, catalog) = await WinGetComSession.ConnectAsync(_factory, ProviderId,
                CompositeSearchBehavior.RemotePackagesFromAllCatalogs, cancellationToken).ConfigureAwait(false);
            var filter = _factory.CreatePackageMatchFilter();
            filter.Field = PackageMatchField.Id;
            filter.Option = PackageFieldMatchOption.EqualsCaseInsensitive;
            filter.Value = packageId;
            var options = _factory.CreateFindPackagesOptions();
            options.Selectors.Add(filter);

            var matches = await FindAsync(catalog, options, cancellationToken).ConfigureAwait(false);
            if (matches.Count != 1)
                return [];

            var chosen = matches[0].DefaultInstallVersion;
            if (version is { Length: > 0 }
                && WinGetComSession.Copy(matches[0].AvailableVersions)
                    .FirstOrDefault(item => item.Version.Equals(version, StringComparison.OrdinalIgnoreCase)) is { } wanted)
                chosen = matches[0].GetPackageVersionInfo(wanted);
            GC.KeepAlive(matches);

            var install = _factory.CreateInstallOptions();
            install.PackageInstallMode = PackageInstallMode.Silent;
            install.AcceptPackageAgreements = true;
            if (scope == PackageScope.User)
                install.PackageInstallScope = PackageInstallScope.User;
            else if (scope == PackageScope.Machine)
                install.PackageInstallScope = PackageInstallScope.SystemOrUnknown;

            var applicable = chosen?.GetApplicableInstaller(install);
            GC.KeepAlive(chosen);
            if (applicable is not { } installer)
                return [];

            var elevation = installer.ElevationRequirement switch
            {
                ElevationRequirement.ElevationRequired => ManifestElevation.Required,
                ElevationRequirement.ElevationProhibited => ManifestElevation.Prohibited,
                ElevationRequirement.ElevatesSelf => ManifestElevation.ElevatesSelf,
                _ => ManifestElevation.Unspecified
            };
            return [new InstallerTraits(elevation, installer.Scope == PackageInstallerScope.System)];
        }, cancellationToken);

    public Task<IReadOnlyList<InstalledPackage>> ListInstalledAsync(CancellationToken cancellationToken) =>
        _local.RunAsync(LocalAsync, cancellationToken);

    public async Task<IReadOnlyList<InstalledPackage>> ListUpgradesAsync(bool includeUnknown, CancellationToken cancellationToken) =>
        UpgradesOf(await _local.RunAsync(LocalAsync, cancellationToken).ConfigureAwait(false), includeUnknown);

    public void ForgetRunningListing() => _local.Forget();

    /// <summary>As atualizações são a própria lista de instalados, só com o que tem versão nova.</summary>
    public static IReadOnlyList<InstalledPackage> UpgradesOf(IReadOnlyList<InstalledPackage> installed, bool includeUnknown) =>
        [.. installed.Where(package => package.AvailableVersion is not null
            && (includeUnknown || !package.InstalledVersion.Equals("Unknown", StringComparison.OrdinalIgnoreCase)))];

    private async Task<IReadOnlyList<InstalledPackage>> LocalAsync(CancellationToken cancellationToken)
    {
        var (_, catalog) = await WinGetComSession.ConnectAsync(_factory, null,
            CompositeSearchBehavior.LocalCatalogs, cancellationToken).ConfigureAwait(false);
        var results = new List<InstalledPackage>();
        foreach (var package in await FindAsync(catalog, _factory.CreateFindPackagesOptions(), cancellationToken).ConfigureAwait(false))
        {
            var installed = package.InstalledVersion?.Version ?? string.Empty;
            var available = package.IsUpdateAvailable ? package.DefaultInstallVersion?.Version : null;
            results.Add(new InstalledPackage(
                new PackageIdentity(ProviderId, package.Id, NullIfEmpty(package.DefaultInstallVersion?.PackageCatalog.Info.Name)),
                package.Name, installed, available));
        }

        return results;
    }

    private static async Task<List<CatalogPackage>> FindAsync(PackageCatalog catalog, FindPackagesOptions options, CancellationToken cancellationToken)
    {
        var found = await WinGetComSession.HoldAsync(catalog,
            source => source.FindPackagesAsync(options).AsTask(cancellationToken)).ConfigureAwait(false);
        if (found.Status != FindPackagesResultStatus.Ok)
            throw new InvalidOperationException($"A consulta COM do WinGet falhou ({found.Status}).");

        return WinGetComSession.Copy(found.Matches).Select(match => match.CatalogPackage).ToList();
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
