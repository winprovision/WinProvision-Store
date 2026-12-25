using System.Collections.Concurrent;
using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Core.Download;
using WinProvision.Core.Elevation;
using WinProvision.Engine.Base;
using WinProvision.Providers.WinGet.Bootstrap;
using WinProvision.Providers.WinGet.Catalog;
using WinProvision.Providers.WinGet.Installer;
using WinProvision.Providers.WinGet.Interop;
using WinProvision.Providers.WinGet.Inventory;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Storage;
using WinProvision.Providers.WinGet.ComCatalog;
using WinProvision.Providers.WinGet.ComInstaller;

namespace WinProvision.Providers.WinGet.Orchestrator;

/// <summary>
/// The only public entry point of the WinGet domain (<see cref="IPackageProvider"/>). Orchestrates the Bootstrap,
/// Catalog, Inventory and Installer specialists and decides the executable to use per context:
/// <list type="bullet">
/// <item><c>NT AUTHORITY\SYSTEM</c> (SetupComplete): only <c>pinget.exe</c> from <c>Tools/</c>; installs default to machine scope.</item>
/// <item>User context: <c>winget.exe</c> when registered; otherwise falls back to a verified <c>pinget.exe</c>.</item>
/// </list>
/// Installed-package listings are cached in the shared snapshot and invalidated after every mutation.
/// </summary>
public sealed class WinGetOrchestrator : PackageProviderBase, IPackageProvider, IPackageSourceProvider, IPackageDetailsProvider, IPackageInstallerDownloader, IPackageOfflineDownloader, IPackageLocationProvider, IPackageInstalledScopeProvider, IPackageManagerInfoProvider, IPackageManualCommandProvider, IPackageReleaseDateSupport, IPackageInstallerHostProvider
{
    public const string Id = WinGetCatalog.ProviderId;

    /// <summary>Só parte dos manifestos do WinGet traz <c>ReleaseDate</c>.</summary>
    public ReleaseDateSupport ReleaseDateSupport => ReleaseDateSupport.Partial;

    private readonly WinGetClient _client;
    private readonly WinGetBootstrap _bootstrap;
    private readonly WinGetCatalog _catalog;
    private readonly WinGetInventory _inventory;
    private readonly WinGetInstaller _installer;
    private readonly IExecutionEnvironment _environment;

    public WinGetOrchestrator(
        WinGetClient client,
        WinGetBootstrap bootstrap,
        WinGetCatalog catalog,
        WinGetInventory inventory,
        WinGetInstaller installer,
        IExecutionEnvironment environment,
        TimeSpan? snapshotTtl = null,
        TimeProvider? clock = null)
        : base(Id, snapshotTtl, clock)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _bootstrap = bootstrap ?? throw new ArgumentNullException(nameof(bootstrap));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        _installer = installer ?? throw new ArgumentNullException(nameof(installer));
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
    }

    public async Task<OperationResult<bool>> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        var probe = await _bootstrap.ProbeAsync(cancellationToken).ConfigureAwait(false);
        if (probe.Value is null)
        {
            SetHealth(ProviderHealth.Unavailable);
            return OperationResults.Fail<bool>(probe.ErrorCode, probe.Message ?? "Falha ao sondar o WinGet.", probe.NativeExitCode);
        }

        SetHealth(probe.Value.IsUsable ? ProviderHealth.Healthy : ProviderHealth.Unavailable);
        return OperationResults.Ok(probe.Value.IsUsable, probe.Value.Health.ToString());
    }

    /// <summary>Quando devolve <c>true</c>, as operações usam o <c>pinget.exe</c> (preferência da tela Gerenciadores).</summary>
    public Func<bool>? PreferPinget { get; set; }

    /// <summary>Caminho personalizado do <c>winget.exe</c> (Direitos de administrador); nulo usa a resolução padrão.</summary>
    public Func<CancellationToken, Task<string?>>? CustomExecutable { get; set; }

    /// <summary>Esquema de nome dos instaladores baixados (Operações de pacotes); nulo mantém o nome do WinGet.</summary>
    public IInstallerDownloadPolicy? DownloadPolicy { get; set; }

    /// <summary>Se "Baixar instalador" guarda o manifesto que o WinGet salva junto; nulo guarda.</summary>
    public Func<bool>? KeepDownloadedManifest { get; set; }

    /// <summary>Pasta atual de um pacote portátil; padrão: o registro.</summary>
    public Func<string, string?> FindPortableLocation { get; set; } = ArpRegistryReader.FindPortableLocation;

    /// <summary>Consultas pela API COM; nulo usa só a linha de comando.</summary>
    public IWinGetComCatalog? ComCatalog { get; set; }

    /// <summary>Operações pela API COM; nulo usa só a linha de comando.</summary>
    public IWinGetComInstaller? ComInstaller { get; set; }

    /// <summary>Preferência "API COM do WinGet"; nulo conta como ligada (modo Padrão: COM e, se falhar, CLI).</summary>
    public Func<bool>? PreferCom { get; set; }

    public async Task<ManagerExecutableInfo> GetManagerInfoAsync(CancellationToken cancellationToken = default)
    {
        var executable = await ResolveExecutableAsync(cancellationToken).ConfigureAwait(false);
        if (executable.Value is not { } path)
            return new ManagerExecutableInfo(null, string.Empty);

        var run = await _client.RunProcessAsync(path, ["--version"], null, cancellationToken).ConfigureAwait(false);
        return new ManagerExecutableInfo(path, run.Value is { Succeeded: true } output ? output.StandardOutput.Trim() : string.Empty);
    }

    /// <summary>Makes WinGet usable through the Bootstrap specialist (repair is allowed only in user context).</summary>
    public async Task<OperationResult> ProvisionAsync(
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _bootstrap.EnsureReadyAsync(progress, cancellationToken).ConfigureAwait(false);
        InvalidateSnapshot();
        ComCatalog?.ForgetRunningListing();
        return result;
    }

    public Task<OperationResult<IReadOnlyList<PackageSearchResult>>> SearchAsync(
        string query,
        int limit = 25,
        CancellationToken cancellationToken = default) =>
        SearchCoreAsync(query, limit, cancellationToken);

    /// <summary>
    /// A busca é a única consulta que começa pela CLI: a COM lê a versão de cada resultado no manifesto, um por um
    /// (338 resultados: 31 s, contra 0,8 s na CLI). A COM fica de reserva.
    /// </summary>
    private async Task<OperationResult<IReadOnlyList<PackageSearchResult>>> SearchCoreAsync(
        string query, int limit, CancellationToken cancellationToken)
    {
        var term = query?.Trim() ?? string.Empty;
        var result = await _catalog.SearchAsync(term, limit, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess || result.ErrorCode is OperationErrorCode.InvalidArgument or OperationErrorCode.Cancelled)
            return result;

        return await QueryComAsync((com, token) => com.SearchAsync(term, limit, token), cancellationToken).ConfigureAwait(false) is { } found
            ? OperationResults.Ok(found)
            : result;
    }

    public async Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetInstalledAsync(CancellationToken cancellationToken = default)
    {
        if (InstalledSnapshot.TryGet(out var cached) && cached is not null)
            return OperationResults.Ok(cached);

        var listing = await QueryComAsync((com, token) => com.ListInstalledAsync(token), cancellationToken).ConfigureAwait(false) is { } fromCom
            ? OperationResults.Ok(fromCom)
            : await _inventory.ListInstalledAsync(cancellationToken).ConfigureAwait(false);
        if (listing.Value is { } installed)
            InstalledSnapshot.Store(installed);

        return listing;
    }

    /// <summary>
    /// Atualizações do <c>winget upgrade</c> sem as que ele lista mas não consegue aplicar: programa instalado por
    /// outro meio (o Edge do Windows, por exemplo) quando o manifesto só tem MSI.
    /// </summary>
    public async Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetUpgradesAsync(
        bool includeUnknown = false,
        CancellationToken cancellationToken = default)
    {
        var listing = await QueryComAsync((com, token) => com.ListUpgradesAsync(includeUnknown, token), cancellationToken).ConfigureAwait(false) is { } fromCom
            ? OperationResults.Ok(await WithoutPinnedAsync(fromCom, cancellationToken).ConfigureAwait(false))
            : await _inventory.ListUpgradesAsync(includeUnknown, cancellationToken).ConfigureAwait(false);
        if (listing.Value is not { Count: > 0 } upgrades)
            return listing;

        using var gate = new SemaphoreSlim(3);
        var blocked = await Task.WhenAll(upgrades.Select(async package =>
        {
            if (!_inventory.IsNonMsiInstall(package))
                return false;

            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await IsTechnologyMismatchAsync(package, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(false);

        return OperationResults.Ok<IReadOnlyList<InstalledPackage>>(
            upgrades.Where((_, index) => !blocked[index]).ToList());
    }

    private readonly ConcurrentDictionary<(string, string, string), bool> _mismatches = new();

    // Se a versão instalada também não era MSI no manifesto, a troca de tipo é real: continua listada, para o
    // usuário poder desinstalar e instalar de novo. Sem resposta do winget, também continua.
    private async Task<bool> IsTechnologyMismatchAsync(InstalledPackage package, CancellationToken cancellationToken)
    {
        if (package.AvailableVersion is not { } available)
            return false;

        var key = (package.Identity.PackageId, package.InstalledVersion, available);
        if (_mismatches.TryGetValue(key, out var known))
            return known;

        var upgrade = await _catalog.ShowAsync(package.Identity.PackageId, available, cancellationToken).ConfigureAwait(false);
        if (upgrade.Value is not { } newer)
            return false;

        var mismatch = IsMsi(newer.InstallerType);
        if (mismatch)
        {
            var installed = await _catalog.ShowAsync(package.Identity.PackageId, package.InstalledVersion, cancellationToken).ConfigureAwait(false);
            mismatch = installed.Value?.InstallerType is not { } type || IsMsi(type);
        }

        _mismatches[key] = mismatch;
        return mismatch;
    }

    private static bool IsMsi(string? installerType) =>
        installerType?.Split(' ')[0].ToLowerInvariant() is "msi" or "wix";

    public string? FindInstallLocation(PackageIdentity identity, string name, string version) =>
        _inventory.ResolveInstallLocation(new InstalledPackage(identity, name, version));

    public Task<OperationResult<PackageDetails>> GetDetailsAsync(PackageIdentity identity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return identity.ProviderId == Id
            ? _catalog.ShowAsync(identity.PackageId, cancellationToken)
            : Task.FromResult(OperationResults.Fail<PackageDetails>(OperationErrorCode.InvalidArgument, "O pacote não pertence ao provedor WinGet."));
    }

    /// <summary>
    /// Compara os hosts da URL do instalador da versão instalada e da nova (um <c>winget show --version</c> para cada).
    /// Sem resposta de um dos manifestos, a mudança é desconhecida e nada é sinalizado.
    /// </summary>
    public async Task<OperationResult<InstallerHostChange?>> CheckInstallerHostChangeAsync(
        PackageIdentity identity, string installedVersion, string newVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (!IsWinGet(identity))
            return OperationResults.Fail<InstallerHostChange?>(OperationErrorCode.InvalidArgument, "O pacote não pertence ao provedor WinGet.");
        if (string.IsNullOrWhiteSpace(installedVersion) || string.IsNullOrWhiteSpace(newVersion)
            || string.Equals(installedVersion, newVersion, StringComparison.OrdinalIgnoreCase))
            return OperationResults.Ok<InstallerHostChange?>(null);

        var installed = await _catalog.ShowAsync(identity.PackageId, installedVersion, cancellationToken).ConfigureAwait(false);
        if (installed.Value is null)
            return OperationResults.Ok<InstallerHostChange?>(null);

        var upgrade = await _catalog.ShowAsync(identity.PackageId, newVersion, cancellationToken).ConfigureAwait(false);
        if (upgrade.Value is null)
            return OperationResults.Ok<InstallerHostChange?>(null);

        return OperationResults.Ok(InstallerHosts.Compare(
            InstallerHosts.FromUrls([installed.Value.InstallerUrl]),
            InstallerHosts.FromUrls([upgrade.Value.InstallerUrl])));
    }

    public async Task<OperationResult> DownloadInstallerAsync(PackageIdentity identity, string directory,
        IProgress<OperationProgress>? progress = null, bool skipHashCheck = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (!IsWinGet(identity))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "O pacote não pertence ao provedor WinGet.");

        var executable = await ResolveExecutableAsync(cancellationToken).ConfigureAwait(false);
        if (executable.Value is null)
            return FailFrom(executable);

        var scheme = DownloadPolicy is null
            ? InstallerNameScheme.PublisherName
            : await DownloadPolicy.GetSchemeAsync(cancellationToken).ConfigureAwait(false);
        var dropManifest = KeepDownloadedManifest?.Invoke() == false;
        var before = scheme is InstallerNameScheme.PublisherName && !dropManifest ? null : ListFiles(directory);

        var result = await _installer.DownloadAsync(identity, directory, executable.Value, progress, skipHashCheck, cancellationToken).ConfigureAwait(false);
        if (before is null || !result.IsSuccess)
            return result;

        if (dropManifest)
            RemoveDownloadedManifest(identity, directory, before);
        if (scheme is not InstallerNameScheme.PublisherName)
            await RenameDownloadedAsync(identity, directory, before, scheme, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>Download com o manifesto e o nome originais, ignorando as preferências de download.</summary>
    public async Task<OperationResult> DownloadForOfflineAsync(PackageIdentity identity, string directory,
        IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (!IsWinGet(identity))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "O pacote não pertence ao provedor WinGet.");

        var executable = await ResolveExecutableAsync(cancellationToken).ConfigureAwait(false);
        return executable.Value is null
            ? FailFrom(executable)
            : await _installer.DownloadAsync(identity, directory, executable.Value, progress, false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Remove só o manifesto que este download criou: arquivo novo que declara o id do pacote.</summary>
    private static void RemoveDownloadedManifest(PackageIdentity identity, string directory, HashSet<string> before)
    {
        var declaration = $"PackageIdentifier: {identity.PackageId}";
        foreach (var file in ListFiles(directory).Where(f => !before.Contains(f) && f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                if (File.ReadLines(file).Any(line => line.Trim().Equals(declaration, StringComparison.OrdinalIgnoreCase)))
                    File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Sobrar um manifesto não invalida o instalador baixado.
            }
        }
    }

    private static HashSet<string> ListFiles(string directory) =>
        Directory.Exists(directory)
            ? new HashSet<string>(Directory.EnumerateFiles(directory), StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Renomeia o instalador recém-baixado pelo esquema escolhido. Só age quando há exatamente um arquivo novo (fora
    /// manifestos YAML) e nunca sobrescreve outro: em qualquer dúvida o nome do WinGet fica como está.
    /// </summary>
    private async Task RenameDownloadedAsync(PackageIdentity identity, string directory, HashSet<string> before,
        InstallerNameScheme scheme, CancellationToken cancellationToken)
    {
        var added = ListFiles(directory).Where(f => !before.Contains(f)
            && !f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)).ToList();
        if (added.Count != 1)
            return;

        var details = await GetDetailsAsync(identity, cancellationToken).ConfigureAwait(false);
        var target = Path.Combine(directory, InstallerFileNaming.Build(
            Path.GetFileName(added[0]), details.Value?.Name, identity.PackageId, details.Value?.Version, details.Value?.InstallerType, scheme));
        if (File.Exists(target) || string.Equals(target, added[0], StringComparison.OrdinalIgnoreCase))
            return;

        try
        {
            File.Move(added[0], target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // O instalador já foi baixado: falhar ao renomear mantém o nome original, sem perder o arquivo.
        }
    }

    public Task<OperationResult<IReadOnlyList<string>>> ListVersionsAsync(PackageIdentity identity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return identity.ProviderId == Id
            ? _catalog.ListVersionsAsync(identity.PackageId, cancellationToken)
            : Task.FromResult(OperationResults.Fail<IReadOnlyList<string>>(OperationErrorCode.InvalidArgument, "O pacote não pertence ao provedor WinGet."));
    }

    public Task<OperationResult<IReadOnlyList<PackageSource>>> GetSourcesAsync(CancellationToken cancellationToken = default) =>
        _catalog.ListSourcesAsync(cancellationToken);

    public Task<OperationResult> AddSourceAsync(string name, string url, CancellationToken cancellationToken = default) =>
        _catalog.AddSourceAsync(name, url, null, cancellationToken);

    public Task<OperationResult> RemoveSourceAsync(string name, CancellationToken cancellationToken = default) =>
        _catalog.RemoveSourceAsync(name, cancellationToken);

    public Task<OperationResult> ResetSourcesAsync(CancellationToken cancellationToken = default) =>
        _catalog.ResetSourcesAsync(cancellationToken);

    public OperationResult<string> BuildInstallCommand(InstallRequest request, bool update)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Manual(update ? WinGetInstallAction.Upgrade : WinGetInstallAction.Install, request.Identity,
            update ? PackageScope.Default : request.Scope, request.Silent, request.Version, request.CustomArguments, request.Force,
            extra: WinGetInstaller.OptionArguments(request));
    }

    public OperationResult<string> BuildUninstallCommand(UninstallRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Manual(WinGetInstallAction.Uninstall, request.Identity, request.Scope, request.Silent,
            purge: request.RemoveData, extra: request.ExtraArguments);
    }

    private static OperationResult<string> Manual(WinGetInstallAction action, PackageIdentity identity, PackageScope scope,
        bool silent, string? version = null, string? customArguments = null, bool force = false, bool purge = false,
        IReadOnlyList<string>? extra = null)
    {
        if (!IsWinGet(identity) || identity.PackageId.Trim() is "" or ['-', ..])
            return OperationResults.Fail<string>(OperationErrorCode.InvalidArgument, "O pacote não pertence ao provedor WinGet.");

        var arguments = WinGetInstaller.BuildArguments(action, identity, scope, silent, version, customArguments, force);
        if (purge)
            arguments = [.. arguments, "--purge"];
        return ManualCommandLine.Format("winget", [.. arguments, .. extra ?? []]);
    }

    /// <summary>Installs a package. Skips the work when the same package (and requested version) is already installed, unless forced.</summary>
    public async Task<OperationResult> InstallAsync(
        InstallRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsWinGet(request.Identity))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "O pacote não pertence ao provedor WinGet.");

        var executable = await ResolveExecutableAsync(cancellationToken).ConfigureAwait(false);
        if (executable.Value is null)
            return FailFrom(executable);

        // A failed listing (for example under SYSTEM, where the MSIX client is unavailable) must not block the install.
        var installed = await GetInstalledAsync(cancellationToken).ConfigureAwait(false);
        if (!request.Force && installed.Value is { } current && IsAlreadySatisfied(current, request.Identity, request.Version))
            return OperationResult.Ok($"'{request.Identity.PackageId}' já está instalado.");

        var scoped = request with { Scope = ResolveScope(request.Scope) };
        scoped = await ApplyManifestElevationAsync(scoped, request.RunElevated, cancellationToken).ConfigureAwait(false);
        if (await TryComAsync(ComAction.Install, scoped, progress, cancellationToken).ConfigureAwait(false) is { } com)
            return Complete(com);
        return Complete(await _installer.InstallAsync(scoped, executable.Value, progress, cancellationToken).ConfigureAwait(false));
    }

    public async Task<OperationResult> UpgradeAsync(
        InstallRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsWinGet(request.Identity))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "O pacote não pertence ao provedor WinGet.");

        var executable = await ResolveExecutableAsync(cancellationToken).ConfigureAwait(false);
        if (executable.Value is null)
            return FailFrom(executable);

        // Nunca "--scope" ao atualizar: o filtro esconde a cópia instalada no outro escopo (APPINSTALLER_CLI_ERROR_NO_APPLICATIONS_FOUND).
        var scoped = request with { Scope = PackageScope.Default };
        if (FindPortableLocation(request.Identity.PackageId) is { } portable)
            scoped = scoped with { InstallLocation = portable };
        if (await IsMachineWideAsync(request.Identity, cancellationToken).ConfigureAwait(false))
            scoped = scoped with { RunElevated = true };
        scoped = await ApplyManifestElevationAsync(scoped, request.RunElevated, cancellationToken).ConfigureAwait(false);
        if (await TryComAsync(ComAction.Upgrade, scoped, progress, cancellationToken).ConfigureAwait(false) is { } com)
            return Complete(com);
        return Complete(await _installer.UpgradeAsync(scoped, executable.Value, progress, cancellationToken).ConfigureAwait(false));
    }

    public async Task<OperationResult> UninstallAsync(
        UninstallRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsWinGet(request.Identity))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "O pacote não pertence ao provedor WinGet.");

        var executable = await ResolveExecutableAsync(cancellationToken).ConfigureAwait(false);
        if (executable.Value is null)
            return FailFrom(executable);

        var scoped = request with { Scope = ResolveScope(request.Scope) };
        if (scoped.Scope == PackageScope.Default && await IsMachineWideAsync(request.Identity, cancellationToken).ConfigureAwait(false))
            scoped = scoped with { RunElevated = true };
        // Antes de desinstalar: depois de uma falha a lista pode já não trazer o nome.
        var local = await FindLocalEntryAsync(scoped, cancellationToken).ConfigureAwait(false);
        // Ids ARP\ são a própria entrada do registro; só valem como prova se ela existia antes.
        var tracked = local ?? (request.Version is null && request.Identity.PackageId.StartsWith(@"ARP\", StringComparison.OrdinalIgnoreCase)
            && IsArpRegistered(request.Identity.PackageId) ? request.Identity.PackageId : null);
        var wasInstalled = InstalledSnapshot.TryGet(out var before) && before is not null && IsAlreadySatisfied(before, request.Identity);
        var entry = local ?? (request.Identity.PackageId.StartsWith(@"ARP\", StringComparison.OrdinalIgnoreCase) ? request.Identity.PackageId : null);
        OperationResult? direct = null;
        if (entry is not null && !scoped.RunElevated && scoped.Scope != PackageScope.Machine
            && _environment.GetCurrent().Privilege == PrivilegeLevel.StandardUser && UninstallerNeedsElevation(entry))
        {
            // Sem isto, o WinGet sem elevação deixaria o desinstalador abrir o próprio UAC.
            scoped = scoped with { RunElevated = true };
            // Com a senha de outra conta, o WinGet elevado não enxerga o registro deste usuário: vai direto ao desinstalador.
            if (entry.StartsWith(@"ARP\User\", StringComparison.OrdinalIgnoreCase) && scoped.ExtraArguments.Count == 0 && !scoped.RemoveData)
                direct = await _installer.TryUninstallLocallyAsync(entry, scoped, progress, cancellationToken,
                    "O desinstalador exige administrador; iniciando pelo WinProvision Elevator...").ConfigureAwait(false);
        }

        var result = direct
            ?? await TryComUninstallAsync(scoped, progress, cancellationToken).ConfigureAwait(false)
            ?? await _installer.UninstallAsync(scoped, executable.Value, progress, cancellationToken).ConfigureAwait(false);

        // Só quando o desinstalador em si falhou. Cancelamento, UAC recusado e política são finais.
        if (direct is null && local is not null && result.Status == OperationStatus.Failed && result.ErrorCode == OperationErrorCode.ProcessNonZeroExit)
            result = await _installer.TryUninstallLocallyAsync(local, scoped, progress, cancellationToken).ConfigureAwait(false)
                ?? result;

        // NSIS e InstallShield se copiam para %TEMP% e devolvem o controle antes de terminar.
        if (tracked is not null && result.Status == OperationStatus.Success)
            result = await ConfirmRemovedAsync(tracked, request.Identity.PackageId, result, progress, cancellationToken).ConfigureAwait(false);

        // Mesmo com falha a lista pode ter mudado (ou já estar velha, como num "pacote não encontrado").
        InvalidateSnapshot();
        ComCatalog?.ForgetRunningListing();

        // O registro decide quando a entrada é conhecida; sem ela, a lista de instalados.
        if (tracked is not null)
        {
            if (result.Status == OperationStatus.Failed && !IsArpRegistered(tracked))
                result = OperationResult.Ok($"'{request.Identity.PackageId}' já não está instalado.");
            if (result.IsSuccess)
                RememberRemoved(request.Identity.PackageId);
            return result;
        }

        result = await ReconcileUninstallAsync(request, result, wasInstalled, GetInstalledAsync,
            async token => (await _catalog.ShowAsync(request.Identity.PackageId, token).ConfigureAwait(false)).IsSuccess,
            cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>O desinstalador desta entrada vai exigir administrador? Padrão: o registro e o manifesto do executável.</summary>
    public Func<string, bool> UninstallerNeedsElevation { get; set; } = UninstallerElevation.IsNeeded;

    /// <summary>A entrada ainda está no "Adicionar ou remover programas"? Padrão: o registro.</summary>
    public Func<string, bool> IsArpRegistered { get; set; } = id => ArpRegistryReader.TryReadUninstallInfo(id) is not null;

    /// <summary>Espera entre as consultas de <see cref="IsArpRegistered"/>.</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

    private async Task<OperationResult> ConfirmRemovedAsync(string arpId, string packageId, OperationResult success,
        IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        var step = TimeSpan.FromSeconds(1);
        for (var elapsed = TimeSpan.Zero; IsArpRegistered(arpId); elapsed += step)
        {
            if (elapsed >= LocalUninstaller.RemovalTimeout)
                return OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit,
                    $"O desinstalador de '{packageId}' terminou, mas o programa continua registrado no Windows.");

            progress?.Report(new OperationProgress("winget.uninstall", Message: "Aguardando o desinstalador terminar..."));
            try
            {
                await Delay(step, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return OperationResult.CancelledResult("Desinstalação cancelada.");
            }
        }

        return success;
    }

    /// <summary>Localiza a entrada do "Adicionar ou remover programas" de um pacote; padrão: o registro.</summary>
    public Func<string?, string?, string?> FindArpEntry { get; set; } = ArpRegistryReader.FindUninstallId;

    private async Task<string?> FindLocalEntryAsync(UninstallRequest request, CancellationToken cancellationToken)
    {
        // Ids ARP\ já têm o próprio fallback no instalador; versão específica fica só com o WinGet.
        if (request.Version is not null
            || request.Identity.PackageId.StartsWith(@"ARP\", StringComparison.OrdinalIgnoreCase)
            || (request.Identity.Source is { Length: > 0 } source && !source.Equals("winget", StringComparison.OrdinalIgnoreCase)))
            return null;

        var installed = await GetInstalledAsync(cancellationToken).ConfigureAwait(false);
        var package = installed.Value?.FirstOrDefault(item =>
            string.Equals(item.Identity.PackageId, request.Identity.PackageId, StringComparison.OrdinalIgnoreCase));
        if (package is null)
            return null;

        var id = FindArpEntry(package.Name, package.InstalledVersion);
        var wanted = request.Scope switch
        {
            PackageScope.Machine => @"ARP\Machine\",
            PackageScope.User => @"ARP\User\",
            _ => @"ARP\"
        };
        return id?.StartsWith(wanted, StringComparison.OrdinalIgnoreCase) == true ? id : null;
    }

    /// <summary>
    /// Chooses the executable for mutating operations: <c>pinget.exe</c> under SYSTEM, <c>winget.exe</c> when registered,
    /// otherwise the verified <c>pinget.exe</c> fallback.
    /// </summary>
    private async Task<OperationResult<string>> ResolveExecutableAsync(CancellationToken cancellationToken)
    {
        var privilege = _environment.GetCurrent().Privilege;
        if (privilege == PrivilegeLevel.System)
        {
            var pinget = await _client.ResolvePingetAsync(cancellationToken).ConfigureAwait(false);
            return pinget.Value is { } portable
                ? OperationResults.Ok(portable.ExecutablePath)
                : OperationResults.Fail<string>(OperationErrorCode.ProviderUnavailable,
                    "Em SYSTEM, o pinget.exe precisa estar em Tools/pinget com SHA-256 válido.");
        }

        if (CustomExecutable is not null
            && await CustomExecutable(cancellationToken).ConfigureAwait(false) is { } custom)
            return OperationResults.Ok(custom);

        if (PreferPinget?.Invoke() == true
            && (await _client.ResolvePingetAsync(cancellationToken).ConfigureAwait(false)).Value is { } preferred)
            return OperationResults.Ok(preferred.ExecutablePath);

        if (_client.ResolveWinGetExecutable() is { } alias)
            return OperationResults.Ok(alias);

        var fallback = await _client.ResolvePingetAsync(cancellationToken).ConfigureAwait(false);
        return fallback.Value is { } fallbackTool
            ? OperationResults.Ok(fallbackTool.ExecutablePath)
            : OperationResults.Fail<string>(OperationErrorCode.ProviderUnavailable,
                "winget.exe não está registrado para este usuário e pinget.exe está indisponível.");
    }

    /// <summary>Under SYSTEM every install is machine-scoped, because there is no user profile to install into.</summary>
    private PackageScope ResolveScope(PackageScope requested)
    {
        if (requested != PackageScope.Default)
            return requested;

        return _environment.GetCurrent().Privilege == PrivilegeLevel.System
            ? PackageScope.Machine
            : PackageScope.Default;
    }

    /// <summary>
    /// A package installed for all users is changed through the elevator, so its installer or uninstaller never raises
    /// its own UAC prompt. No <c>--scope</c> is added: WinGet keeps choosing the installed copy.
    /// </summary>
    private async Task<bool> IsMachineWideAsync(PackageIdentity identity, CancellationToken cancellationToken) =>
        _inventory.IsMachineWide(identity.PackageId, await InstalledNameAsync(identity, cancellationToken).ConfigureAwait(false));

    public async Task<bool> IsInstalledForCurrentUserOnlyAsync(PackageIdentity identity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return _inventory.IsCurrentUserOnly(identity.PackageId, await InstalledNameAsync(identity, cancellationToken).ConfigureAwait(false));
    }

    private async Task<string?> InstalledNameAsync(PackageIdentity identity, CancellationToken cancellationToken) =>
        (await GetInstalledAsync(cancellationToken).ConfigureAwait(false)).Value?.FirstOrDefault(package =>
            string.Equals(package.Identity.PackageId, identity.PackageId, StringComparison.OrdinalIgnoreCase))?.Name;

    // Uma falha de ativação vale por um tempo: não repete o custo da COM a cada consulta.
    private static readonly TimeSpan ComQueryCooldown = TimeSpan.FromSeconds(60);
    private long _comBlockedUntil;

    /// <summary>
    /// Limite de uma consulta COM. Fica bem abaixo do limite por provedor das listagens (60 s), para sobrar tempo à CLI
    /// quando a COM trava.
    /// </summary>
    public TimeSpan ComQueryTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>COM ligada, sem pinget escolhido e sem executável personalizado (mesma regra do UniGetUI).</summary>
    private async Task<bool> IsComSelectedAsync(CancellationToken cancellationToken) =>
        PreferCom?.Invoke() != false
        && PreferPinget?.Invoke() != true
        && (CustomExecutable is null || await CustomExecutable(cancellationToken).ConfigureAwait(false) is null);

    /// <summary>Nulo manda o chamador usar a linha de comando.</summary>
    private async Task<IReadOnlyList<T>?> QueryComAsync<T>(Func<IWinGetComCatalog, CancellationToken, Task<IReadOnlyList<T>>> query,
        CancellationToken cancellationToken)
    {
        if (ComCatalog is not { } com || Environment.TickCount64 < Interlocked.Read(ref _comBlockedUntil)
            || !await IsComSelectedAsync(cancellationToken).ConfigureAwait(false))
            return null;

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(ComQueryTimeout);
        try
        {
            // WaitAsync: a chamada COM travada pode nem observar o cancelamento.
            return await query(com, limit.Token).WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Qualquer falha da COM cai na CLI: é a segunda tentativa do modo Padrão.
            Interlocked.Exchange(ref _comBlockedUntil, Environment.TickCount64 + (long)ComQueryCooldown.TotalMilliseconds);
            AppLog.Warn($"API COM do WinGet indisponível; usando a CLI. {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Liga <see cref="InstallRequest.RunElevated"/> conforme o manifesto, nos dois caminhos (COM e CLI). Um instalador
    /// que proíbe elevação só a mantém quando o próprio usuário a pediu.
    /// </summary>
    private async Task<InstallRequest> ApplyManifestElevationAsync(
        InstallRequest request, bool askedByUser, CancellationToken cancellationToken)
    {
        if (askedByUser || _environment.GetCurrent().Privilege != PrivilegeLevel.StandardUser
            || (request.Identity.Source is { Length: > 0 } source && !source.Equals("winget", StringComparison.OrdinalIgnoreCase)))
            return request;

        var traits = await QueryComAsync((com, token) => com.GetInstallerTraitsAsync(
            request.Identity.PackageId, request.Version, request.Scope, token), cancellationToken).ConfigureAwait(false);
        if (traits is not [var installer, ..])
            return request;

        if (installer.Elevation == ManifestElevation.Prohibited)
            return request with { RunElevated = false };

        return installer.NeedsElevation(request.Scope) ? request with { RunElevated = true } : request;
    }

    // A API COM não conhece os pins do usuário, que o "winget upgrade" respeita.
    private async Task<IReadOnlyList<InstalledPackage>> WithoutPinnedAsync(
        IReadOnlyList<InstalledPackage> upgrades, CancellationToken cancellationToken)
    {
        if (upgrades.Count == 0)
            return upgrades;

        var pins = await _inventory.ListPinsAsync(cancellationToken).ConfigureAwait(false);
        if (pins.Value is not { Count: > 0 } pinned)
            return upgrades;

        var ids = pinned.Select(pin => pin.PackageId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return upgrades.Where(package => !ids.Contains(package.Identity.PackageId)).ToList();
    }

    private Task<OperationResult?> TryComAsync(ComAction action, InstallRequest request,
        IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        // Só a CLI cumpre argumentos próprios, ignorar hash, pré-lançamento e arquitetura escolhida.
        if (!string.IsNullOrWhiteSpace(request.CustomArguments) || request.ExtraArguments.Count > 0
            || request.SkipHashCheck || request.PreRelease || request.Architecture is not null)
            return Task.FromResult<OperationResult?>(null);

        return ExecuteComAsync(request.Identity,
            new ComOperationRequest(action, request.Identity.PackageId, request.Version, request.Scope, request.Silent,
                request.Force, string.IsNullOrWhiteSpace(request.InstallLocation) ? null : request.InstallLocation),
            request.RunElevated || request.Scope == PackageScope.Machine, progress, cancellationToken);
    }

    private Task<OperationResult?> TryComUninstallAsync(UninstallRequest request,
        IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        if (request.ExtraArguments.Count > 0 || request.RemoveData || request.Version is not null)
            return Task.FromResult<OperationResult?>(null);

        return ExecuteComAsync(request.Identity,
            new ComOperationRequest(ComAction.Uninstall, request.Identity.PackageId, Scope: request.Scope, Silent: request.Silent),
            request.RunElevated || request.Scope == PackageScope.Machine, progress, cancellationToken);
    }

    private async Task<OperationResult?> ExecuteComAsync(PackageIdentity identity, ComOperationRequest request,
        bool needsElevation, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        // Ids de ARP/MSIX e outras fontes (msstore) continuam na CLI.
        if (ComInstaller is not { } com || !request.IsValid()
            || (identity.Source is { Length: > 0 } source && !source.Equals("winget", StringComparison.OrdinalIgnoreCase))
            || !await IsComSelectedAsync(cancellationToken).ConfigureAwait(false))
            return null;

        var outcome = await com.ExecuteAsync(request, needsElevation, progress, cancellationToken).ConfigureAwait(false);
        if (!outcome.CanFallback)
            return outcome.Result;

        AppLog.Warn($"{outcome.Result.Message} Tentando pela CLI do WinGet.");
        progress?.Report(new OperationProgress("winget.com", Message: "API COM indisponível; usando a CLI do WinGet..."));
        return null;
    }

    private OperationResult Complete(OperationResult result)
    {
        ComCatalog?.ForgetRunningListing();
        if (result.IsSuccess)
            InvalidateSnapshot();
        return result;
    }

    private static bool IsWinGet(PackageIdentity identity) =>
        string.Equals(identity.ProviderId, Id, StringComparison.OrdinalIgnoreCase);

    private static OperationResult FailFrom(OperationResult<string> resolved) =>
        OperationResult.Fail(resolved.ErrorCode, resolved.Message ?? "Nenhum executável do WinGet disponível.", resolved.NativeExitCode);
}
