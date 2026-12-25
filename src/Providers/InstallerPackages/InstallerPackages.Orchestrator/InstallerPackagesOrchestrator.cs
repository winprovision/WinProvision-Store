using System.Runtime.InteropServices;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Core.Diagnostics;
using WinProvision.Engine.Base;
using WinProvision.Engine.Base.Versioning;
using WinProvision.Providers.InstallerPackages.Catalog;
using WinProvision.Providers.InstallerPackages.Installer;
using WinProvision.Providers.InstallerPackages.Interop;
using WinProvision.Providers.InstallerPackages.Inventory;

namespace WinProvision.Providers.InstallerPackages.Orchestrator;

/// <summary>
/// Entrada pública do Installer packages: instaladores <c>.exe</c> e <c>.msi</c> que o usuário ou a empresa publica numa pasta
/// ou num servidor https. Sem fontes cadastradas o provedor não lista nada.
/// </summary>
public sealed class InstallerPackagesOrchestrator : PackageProviderBase, IPackageProvider, IPackageSourceProvider, IPackageSourceTrustProvider,
    IPackageDetailsProvider, IPackageInstallerDownloader, IPackageLocationProvider, IPackageManagerInfoProvider,
    IPackageInteractiveOnly, IPackageSourceProblemProvider, IPackageOfflineDownloader, IPackageFileInstaller
{
    public const string Id = InstallerPackagesIdentity.ProviderId;

    private readonly FeedSourceStore _sources;
    private readonly FeedReader _feeds;
    private readonly InstalledFeedPackages _inventory;
    private readonly FeedPackageInstaller _installer;
    private readonly Architecture _machine;

    public InstallerPackagesOrchestrator(FeedSourceStore sources, FeedReader feeds, InstalledFeedPackages inventory, FeedPackageInstaller installer,
        Architecture? machine = null)
        : base(Id)
    {
        _sources = sources ?? throw new ArgumentNullException(nameof(sources));
        _feeds = feeds ?? throw new ArgumentNullException(nameof(feeds));
        _inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        _installer = installer ?? throw new ArgumentNullException(nameof(installer));
        _machine = machine ?? RuntimeInformation.OSArchitecture;
    }

    public Task<OperationResult<bool>> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            _ = _sources.Load();
        }
        catch (Exception ex) when (FeedReader.IsFeedFailure(ex))
        {
            SetHealth(ProviderHealth.Unavailable);
            return Task.FromResult(OperationResults.Fail<bool>(OperationErrorCode.CatalogError, ex.Message));
        }

        var usable = File.Exists(FeedPackageInstaller.MsiExecPath);
        SetHealth(usable ? ProviderHealth.Healthy : ProviderHealth.Unavailable);
        return Task.FromResult(OperationResults.Ok(usable));
    }

    public Task<ManagerExecutableInfo> GetManagerInfoAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new ManagerExecutableInfo(
            File.Exists(FeedPackageInstaller.MsiExecPath) ? FeedPackageInstaller.MsiExecPath : null, $"Windows {Environment.OSVersion.Version}"));

    public async Task<OperationResult<IReadOnlyList<PackageSearchResult>>> SearchAsync(string query, int limit = 25, CancellationToken cancellationToken = default)
    {
        query = query?.Trim() ?? "";
        var (offers, failure) = await LatestAsync(cancellationToken).ConfigureAwait(false);
        // Uma fonte fora do ar não esconde os resultados das outras.
        if (offers.Count == 0 && failure is not null)
            return OperationResults.Fail<IReadOnlyList<PackageSearchResult>>(OperationErrorCode.CatalogError, failure);

        return OperationResults.Ok<IReadOnlyList<PackageSearchResult>>(offers
            .Where(o => o.Item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || o.Item.Id.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(limit)
            .Select(o => new PackageSearchResult(IdentityOf(o), o.Item.Name, o.Item.Version, o.Item.Details.Publisher))
            .ToArray());
    }

    public async Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetInstalledAsync(CancellationToken cancellationToken = default)
    {
        if (InstalledSnapshot.TryGet(out var cached) && cached is not null)
            return OperationResults.Ok(cached);

        var (installed, failure) = await ListInstalledAsync(cancellationToken).ConfigureAwait(false);
        if (failure is not null)
            return OperationResults.Fail<IReadOnlyList<InstalledPackage>>(OperationErrorCode.CatalogError, failure);

        IReadOnlyList<InstalledPackage> packages = installed.Select(p => ToPackage(p, null)).ToArray();
        InstalledSnapshot.Store(packages);
        return OperationResults.Ok(packages);
    }

    public async Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetUpgradesAsync(bool includeUnknown = false, CancellationToken cancellationToken = default)
    {
        var (installed, failure) = await ListInstalledAsync(cancellationToken).ConfigureAwait(false);
        return failure is not null
            ? OperationResults.Fail<IReadOnlyList<InstalledPackage>>(OperationErrorCode.CatalogError, failure)
            : OperationResults.Ok<IReadOnlyList<InstalledPackage>>(installed.Where(p => p.HasUpdate).Select(p => ToPackage(p, p.Offer.Item.Version)).ToArray());
    }

    public async Task<OperationResult> InstallAsync(InstallRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Force)
        {
            var installed = await GetInstalledAsync(cancellationToken).ConfigureAwait(false);
            if (installed.Value is { } current && IsAlreadySatisfied(current, request.Identity, request.Version))
                return OperationResult.Ok($"'{request.Identity.PackageId}' já está instalado.");
        }

        return await RunInstallerAsync(request, progress, cancellationToken).ConfigureAwait(false);
    }

    public Task<OperationResult> UpgradeAsync(InstallRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return RunInstallerAsync(request, progress, cancellationToken);
    }

    public async Task<OperationResult> UninstallAsync(UninstallRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (installed, failure) = await ListInstalledAsync(cancellationToken).ConfigureAwait(false);
        if (installed.FirstOrDefault(p => SameId(p.Offer, request.Identity)) is not { } package)
        {
            if (failure is null && await IsKnownAndAbsentAsync(request.Identity, cancellationToken).ConfigureAwait(false))
                return OperationResult.Ok($"'{request.Identity.PackageId}' já não está instalado.");
            return OperationResult.Fail(OperationErrorCode.PackageNotFound, failure ?? $"'{request.Identity.PackageId}' não está entre os programas instalados.");
        }

        var result = await _installer.UninstallAsync(package.Offer.Item.Name, package.Offer.Item.Details, package.Entry, request,
            _inventory.ReadEntries, progress, cancellationToken).ConfigureAwait(false);
        InvalidateSnapshot();
        return result;
    }

    /// <summary>
    /// O id está em alguma fonte e o programa não está no Windows. Um programa de mesmo nome com outro código de produto
    /// conta como instalado: dizer que saiu seria falso.
    /// </summary>
    private async Task<bool> IsKnownAndAbsentAsync(PackageIdentity identity, CancellationToken cancellationToken)
    {
        var (offers, _) = await ListAsync(currentOnly: false, cancellationToken).ConfigureAwait(false);
        var known = offers.Where(o => SameId(o, identity)).ToArray();
        var entries = _inventory.ReadEntries();
        return known.Length > 0 && known.All(o => InstalledMatcher.FindByName(o.Item, entries) is null);
    }

    public async Task<OperationResult> DownloadInstallerAsync(PackageIdentity identity, string directory,
        IProgress<OperationProgress>? progress = null, bool skipHashCheck = false, CancellationToken cancellationToken = default)
    {
        var (offer, failure) = await FindCurrentAsync(identity, null, cancellationToken).ConfigureAwait(false);
        return offer is null
            ? OperationResult.Fail(OperationErrorCode.PackageNotFound, failure!)
            : await _installer.DownloadAsync(offer, directory, progress, cancellationToken).ConfigureAwait(false);
    }

    public async Task<OperationResult> DownloadForOfflineAsync(PackageIdentity identity, string directory,
        IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var (offer, failure) = await FindCurrentAsync(identity, null, cancellationToken).ConfigureAwait(false);
        if (offer is null)
            return OperationResult.Fail(OperationErrorCode.PackageNotFound, failure!);
        if (NeedsWindow(offer.Item))
            return OperationResult.Fail(OperationErrorCode.NotSupported, $"'{offer.Item.Name}' não tem instalação silenciosa conhecida.");

        var result = await _installer.DownloadAsync(offer, directory, progress, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
            await InstallerFile.WriteManifestAsync(Path.Combine(directory, "manifesto.json"), offer.Item.Id, offer.Item.Name, offer.Item.Version,
                offer.Item.Architectures, offer.Item.Details, cancellationToken).ConfigureAwait(false);
        return result;
    }

    public async Task<OperationResult<PackageDetails>> GetDetailsAsync(PackageIdentity identity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var (offers, failure) = await LatestAsync(cancellationToken).ConfigureAwait(false);
        if (Newest(offers.Where(o => Matches(o, identity))) is not { } offer)
            return OperationResults.Fail<PackageDetails>(OperationErrorCode.PackageNotFound, failure ?? $"'{identity.PackageId}' não está em nenhuma fonte.");

        var item = offer.Item;
        return OperationResults.Ok(new PackageDetails(IdentityOf(offer), item.Name, item.Version, item.Details.Publisher)
        {
            InstallerType = InstallerKinds.Describe(item.Details.Kind) + (NeedsWindow(item) ? " — sem instalação silenciosa" : ""),
            InstallerUrl = item.Location.IsFile ? item.Location.LocalPath : item.Location.AbsoluteUri,
            InstallerSha256 = item.Sha256,
        });
    }

    public async Task<bool> RequiresInteractiveAsync(PackageIdentity identity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var (offers, _) = await LatestAsync(cancellationToken).ConfigureAwait(false);
        return Newest(offers.Where(o => Matches(o, identity))) is { } offer && NeedsWindow(offer.Item);
    }

    public async Task<IReadOnlyList<string>> GetSourceProblemsAsync(CancellationToken cancellationToken = default)
    {
        _feeds.Forget();
        _ = await ListAsync(currentOnly: false, cancellationToken).ConfigureAwait(false);
        try
        {
            return _sources.Load().SelectMany(source => _feeds.Problems(source.Location)).ToArray();
        }
        catch (Exception ex) when (FeedReader.IsFeedFailure(ex))
        {
            return [ex.Message];
        }
    }

    private static bool NeedsWindow(FeedItem item) =>
        item.Details.InstallArguments is null && InstallerKinds.InstallArguments(item.Details.Kind) is null;

    public async Task<OperationResult<IReadOnlyList<string>>> ListVersionsAsync(PackageIdentity identity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var (offers, failure) = await ListAsync(currentOnly: false, cancellationToken).ConfigureAwait(false);
        var versions = offers.Where(o => Matches(o, identity) && InstallerFile.ArchitectureFit(o.Item.Architectures, _machine) > 0).Select(o => o.Item.Version).ToArray();
        return versions.Length == 0
            ? OperationResults.Fail<IReadOnlyList<string>>(OperationErrorCode.PackageNotFound, failure ?? $"'{identity.PackageId}' não está em nenhuma fonte.")
            : OperationResults.Ok(VersionComparer.SortDescending(versions));
    }

    public string? FindInstallLocation(PackageIdentity identity, string name, string version)
    {
        ArgumentNullException.ThrowIfNull(identity);
        // Chamado fora da thread da interface (contrato); usa a listagem já em memória quando houver.
        var (installed, _) = ListInstalledAsync(CancellationToken.None).GetAwaiter().GetResult();
        var folder = installed.FirstOrDefault(p => SameId(p.Offer, identity))?.Entry.InstallLocation?.Trim('"');
        return Directory.Exists(folder) ? folder : null;
    }

    public Task<OperationResult<IReadOnlyList<PackageSource>>> GetSourcesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return Task.FromResult(OperationResults.Ok<IReadOnlyList<PackageSource>>(_sources.Load()
                .Select(f => new PackageSource(Id, f.Name, f.Location.IsFile ? f.Location.LocalPath : f.Location.AbsoluteUri, f.AllowUnsigned)).ToArray()));
        }
        catch (Exception ex) when (FeedReader.IsFeedFailure(ex))
        {
            return Task.FromResult(OperationResults.Fail<IReadOnlyList<PackageSource>>(OperationErrorCode.CatalogError, ex.Message));
        }
    }

    public Task<OperationResult> AddSourceAsync(string name, string url, CancellationToken cancellationToken = default) => Changed(_sources.Add(name, url));

    public Task<OperationResult> RemoveSourceAsync(string name, CancellationToken cancellationToken = default) => Changed(_sources.Remove(name));

    public Task<OperationResult> SetSourceTrustedAsync(string name, bool trusted, CancellationToken cancellationToken = default) =>
        Changed(_sources.SetAllowUnsigned(name, trusted));

    public Task<OperationResult> ResetSourcesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Fail(OperationErrorCode.NotSupported, "O Installer packages não tem fontes padrão. Nenhuma alteração foi feita."));

    private Task<OperationResult> Changed(OperationResult result)
    {
        _feeds.Forget();
        InvalidateSnapshot();
        return Task.FromResult(result);
    }

    private async Task<OperationResult> RunInstallerAsync(InstallRequest request, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        var (offer, failure) = await FindCurrentAsync(request.Identity, request.Version, cancellationToken).ConfigureAwait(false);
        if (offer is null)
            return OperationResult.Fail(OperationErrorCode.PackageNotFound, failure!);

        return await InstallOfferAsync(offer, request, progress, cancellationToken).ConfigureAwait(false);
    }

    private async Task<OperationResult> InstallOfferAsync(FeedOffer offer, InstallRequest request, IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var before = _inventory.ReadEntries().ToArray();
        var result = await _installer.InstallAsync(offer, request, progress, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess && !_inventory.RecordInstalled(offer.Item, before))
            AppLog.Warn($"{offer.Item.Id} foi instalado, mas não aparece nos programas do Windows. Informe \"uninstallKey\" ou \"displayName\" no manifesto.");
        InvalidateSnapshot();
        return result;
    }

    public Task<OperationResult<PackageFileInfo>> InspectFileAsync(string path, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            try
            {
                var offer = OfferFromFile(path, allowUnsigned: false);
                return OperationResults.Ok(new PackageFileInfo(offer.Item.Id, offer.Item.Name, offer.Item.Version, offer.Item.Details.Publisher,
                    _installer.Signer(path), IsInstalled(offer), offer.Item.Details.PerUser));
            }
            catch (Exception ex) when (FeedReader.IsFeedFailure(ex))
            {
                return OperationResults.Fail<PackageFileInfo>(OperationErrorCode.CatalogError, ex.Message);
            }
        }, cancellationToken);

    public async Task<OperationResult> InstallFileAsync(string path, bool allowUnsigned, IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        FeedOffer offer;
        try
        {
            offer = OfferFromFile(path, allowUnsigned);
        }
        catch (Exception ex) when (FeedReader.IsFeedFailure(ex))
        {
            return OperationResult.Fail(OperationErrorCode.CatalogError, ex.Message);
        }

        if (IsInstalled(offer))
            return OperationResult.Ok($"'{offer.Item.Name}' já está instalado.");
        if (!allowUnsigned && _installer.Signer(path) is null)
            return OperationResult.Fail(OperationErrorCode.InvalidArgument,
                $"O instalador de '{offer.Item.Name}' não tem uma assinatura digital válida. Para executá-lo assim mesmo, aceite instaladores sem assinatura (--allow-unsigned).");
        return await InstallOfferAsync(offer, new InstallRequest(IdentityOf(offer)), progress, cancellationToken).ConfigureAwait(false);
    }

    // Um arquivo solto vira uma oferta de pasta que não é cadastrada em lugar nenhum.
    private static FeedOffer OfferFromFile(string path, bool allowUnsigned)
    {
        var full = Path.GetFullPath(path);
        var metadata = InstallerFile.Read(full);
        var source = new FeedSource("offline", new Uri(Path.GetDirectoryName(full)!), allowUnsigned);
        return new FeedOffer(source, new FeedItem(metadata.Id, metadata.Name, metadata.Version, new Uri(full), null,
            new FileInfo(full).Length, metadata.Architectures, metadata.Details));
    }

    // Um arquivo solto não repete a instalação: nem pela identificação do manifesto, nem quando o programa já está lá,
    // nesta versão ou mais nova, com outro código de produto (o do WinGet muda a cada versão).
    private bool IsInstalled(FeedOffer offer) => _inventory.Match([offer]).Any(installed => !installed.HasUpdate)
        || InstalledMatcher.FindByNameAtLeast(offer.Item, _inventory.ReadEntries()) is not null;

    /// <summary>O pacote como o feed o publica agora: nunca a partir de uma listagem guardada.</summary>
    private async Task<(FeedOffer? Offer, string? Failure)> FindCurrentAsync(PackageIdentity identity, string? version, CancellationToken cancellationToken)
    {
        _feeds.Forget();
        var (offers, failure) = await ListAsync(currentOnly: true, cancellationToken).ConfigureAwait(false);
        var candidates = offers.Where(o => Matches(o, identity) && (string.IsNullOrWhiteSpace(version) || o.Item.Version == version)).ToArray();
        var offer = Newest(candidates.GroupBy(o => o.Feed).SelectMany(feed => FeedReader.Latest(feed.Select(o => o.Item), _machine).Select(item => new FeedOffer(feed.Key, item))));
        return offer is not null
            ? (offer, null)
            : (null, failure ?? $"Nenhuma fonte publica '{identity.PackageId}'{(string.IsNullOrWhiteSpace(version) ? "" : " " + version)} para este computador.");
    }

    private async Task<(IReadOnlyList<InstalledOffer> Installed, string? Failure)> ListInstalledAsync(CancellationToken cancellationToken)
    {
        var (offers, failure) = await LatestAsync(cancellationToken).ConfigureAwait(false);
        return (offers.Count == 0 ? [] : await Task.Run(() => _inventory.Match(offers), cancellationToken).ConfigureAwait(false), failure);
    }

    private async Task<(IReadOnlyList<FeedOffer> Offers, string? Failure)> LatestAsync(CancellationToken cancellationToken)
    {
        var (offers, failure) = await ListAsync(currentOnly: false, cancellationToken).ConfigureAwait(false);
        return (offers.GroupBy(o => o.Feed).SelectMany(feed => FeedReader.Latest(feed.Select(o => o.Item), _machine).Select(item => new FeedOffer(feed.Key, item))).ToArray(), failure);
    }

    private async Task<(List<FeedOffer> Offers, string? Failure)> ListAsync(bool currentOnly, CancellationToken cancellationToken)
    {
        var offers = new List<FeedOffer>();
        string? failure = null;
        IReadOnlyList<FeedSource> sources;
        try
        {
            sources = _sources.Load();
        }
        catch (Exception ex) when (FeedReader.IsFeedFailure(ex))
        {
            return (offers, ex.Message);
        }

        foreach (var source in sources)
        {
            try
            {
                offers.AddRange((await _feeds.ListAsync(source.Location, currentOnly, cancellationToken).ConfigureAwait(false)).Select(item => new FeedOffer(source, item)));
            }
            catch (Exception ex) when (FeedReader.IsFeedFailure(ex))
            {
                AppLog.Warn($"Fonte '{source.Name}': {ex.Message}");
                failure ??= $"Fonte '{source.Name}': {ex.Message}";
            }
        }

        return (offers, failure);
    }

    private static FeedOffer? Newest(IEnumerable<FeedOffer> offers) =>
        offers.OrderByDescending(o => o.Item.Version, Comparer<string>.Create(VersionComparer.Compare)).FirstOrDefault();

    private static bool SameId(FeedOffer offer, PackageIdentity identity) =>
        string.Equals(offer.Item.Id, identity.PackageId, StringComparison.OrdinalIgnoreCase);

    private static bool Matches(FeedOffer offer, PackageIdentity identity) =>
        SameId(offer, identity) && (string.IsNullOrWhiteSpace(identity.Source) || string.Equals(offer.Feed.Name, identity.Source, StringComparison.OrdinalIgnoreCase));

    private static PackageIdentity IdentityOf(FeedOffer offer) => new(Id, offer.Item.Id, offer.Feed.Name);

    private static InstalledPackage ToPackage(InstalledOffer package, string? available) => new(
        IdentityOf(package.Offer), package.Offer.Item.Name, package.InstalledVersion, available, package.Entry.PerMachine ? PackageScope.Machine : PackageScope.User);
}
