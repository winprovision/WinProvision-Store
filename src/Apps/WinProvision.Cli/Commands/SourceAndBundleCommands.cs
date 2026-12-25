using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Extensions.OfflinePackage;
using WinProvision.Engine.Base.Bundles;
using WinProvision.Cli.Runtime;
using static WinProvision.Cli.Commands.CliContext;
using WinProvision.Orchestration;
using WinProvision.Providers.InstallerPackages.Catalog;
using static WinProvision.Cli.Runtime.CliRunner;

namespace WinProvision.Cli.Commands;

/// <summary>Fontes e bundles: source, export e import.</summary>
internal sealed class SourceAndBundleCommands(CliContext context)
{
    private readonly CliServices services = context.Services;

    /// <summary>
    /// Gerenciamento de fontes. <c>list</c> lista os provedores registrados. <c>add</c>, <c>remove</c> e <c>reset</c>
    /// são delegados ao provedor que implementa <see cref="IPackageSourceProvider"/>; se não implementa, falham com
    /// <c>NotSupported</c> sem alterar nada.
    /// </summary>
    public async Task<int> SourceVerbAsync(CliArguments cli, CancellationToken ct)
    {
        if (cli.Subcommand == "list")
        {
            var filter = ProviderIdFor(cli.Value("provider"));
            var items = new List<CliItem>();
            foreach (var providerId in services.Registry.ProviderIds.Where(id => filter is null || id == filter))
            {
                var resolved = services.Registry.Resolve(providerId);
                items.Add(new CliItem("source", null, providerId, null, null, null,
                    resolved.IsSuccess ? "disponível" : "indisponível",
                    resolved.IsSuccess ? null : resolved.Message));

                // No Installer packages as fontes são tudo o que ele oferece: pedidas pelo nome, aparecem uma a uma.
                if (filter == ProviderIds.InstallerPackages && resolved.Value is IPackageSourceProvider feeds)
                {
                    var listed = await feeds.GetSourcesAsync(ct);
                    if (listed.Value is null)
                        return context.EmitOperation(cli, "source list", providerId, OperationResult.Fail(listed.ErrorCode, listed.Message ?? "falha ao ler as fontes."));
                    items.AddRange(listed.Value.Select(feed => new CliItem("source", providerId, feed.Name, null, null, null,
                        feed.IsTrusted ? "aceita sem assinatura" : "exige assinatura", feed.Url)));
                }
            }

            return context.Emit(cli, "source list", ExitCodes.Success, "success", null, items);
        }

        var targetId = ProviderIdFor(cli.Value("provider")) ?? ProviderIds.WinGet;
        var targetResolved = services.Registry.Resolve(targetId);
        if (!targetResolved.IsSuccess || targetResolved.Value is null)
        {
            var unavailable = new CliFailure(targetId, nameof(OperationErrorCode.ProviderUnavailable), targetResolved.Message ?? "provedor indisponível.");
            return context.Emit(cli, $"source {cli.Subcommand}", ExitCodes.Failure, "failed", null, null, [unavailable]);
        }

        if (targetResolved.Value is not IPackageSourceProvider targetSources)
        {
            var unsupported = new CliFailure(targetId, nameof(OperationErrorCode.NotSupported),
                $"'source {cli.Subcommand}' não é suportado pelo provedor {targetId}. Nenhuma alteração foi feita.");
            return context.Emit(cli, $"source {cli.Subcommand}", ExitCodes.Failure, "failed", null, null, [unsupported]);
        }

        var result = cli.Subcommand switch
        {
            "add" => await targetSources.AddSourceAsync(cli.Value("name")!, cli.Value("url")!, ct),
            "remove" => await targetSources.RemoveSourceAsync(cli.Value("name")!, ct),
            _ => await targetSources.ResetSourcesAsync(ct),
        };
        if (result.IsSuccess && cli.Has("allow-unsigned") && targetResolved.Value is IPackageSourceTrustProvider trust)
            result = await trust.SetSourceTrustedAsync(cli.Value("name")!, true, ct);
        return context.EmitOperation(cli, $"source {cli.Subcommand}", targetId, result);
    }

    /// <summary><c>pkg-index</c>: publica uma pasta de instaladores como fonte https do Installer packages.</summary>
    public async Task<int> PackageIndexAsync(CliArguments cli, CancellationToken ct)
    {
        try
        {
            var report = await FeedIndexWriter.WriteAsync(cli.Positional(0)!, ct);
            var items = report.Packages.Select(p => new CliItem("package", ProviderIds.InstallerPackages, p.Id, p.Name, p.Version, null, "indexado", p.File)).ToList();
            var skipped = report.Skipped.Select(p => new CliFailure(ProviderIds.InstallerPackages, nameof(OperationErrorCode.CatalogError), $"{p.File}: {p.Reason}")).ToList();
            var (code, status) = skipped.Count == 0 ? (ExitCodes.Success, "success") : (ExitCodes.Partial, "partial");
            return context.Emit(cli, "pkg-index", code, status, $"{report.IndexPath}: {items.Count} pacote(s).", items, skipped);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return context.Emit(cli, "pkg-index", ExitCodes.Failure, "failed", null, null,
                [new CliFailure(ProviderIds.InstallerPackages, nameof(OperationErrorCode.CatalogError), ex.Message)]);
        }
    }

    /// <summary><c>offline export</c>: monta o ZIP com os instaladores de uma coleção.</summary>
    public async Task<int> OfflineExportAsync(CliArguments cli, CancellationToken ct)
    {
        const string command = "offline export";
        var bundlePath = Path.GetFullPath(cli.Positional(0)!);
        var zipPath = Path.GetFullPath(cli.Positional(1)!);
        if (!File.Exists(bundlePath) || !zipPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return context.Emit(cli, command, ExitCodes.Usage, "invalid_argument", null, null,
                [new CliFailure(bundlePath, nameof(OperationErrorCode.InvalidArgument), "informe uma coleção que exista e um destino .zip.")]);
        }

        var parsed = PackageBundleCodec.Parse(await File.ReadAllBytesAsync(bundlePath, ct));
        if (!parsed.IsSuccess || parsed.Value is null)
            return context.Emit(cli, command, ExitCodes.From(parsed), "invalid_argument", null, null, [FailureOf(bundlePath, parsed)]);

        var requests = parsed.Value.Entries.Select(e => new OfflineRequest(e.ProviderId, e.PackageId, e.Name ?? e.PackageId, e.Version)).ToList();
        var builder = new OfflinePackageBuilder((request, directory, token) => services.Packages.DownloadForOfflineAsync(
            new PackageIdentity(request.ProviderId, request.PackageId, null), directory, token), AppContext.BaseDirectory);
        OfflineBuildReport report;
        try
        {
            using var progress = context.ProgressFor(cli, Path.GetFileName(zipPath));
            report = await builder.BuildAsync(requests, zipPath, progress, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return context.Emit(cli, command, ExitCodes.Failure, "failed", null, null,
                [new CliFailure(zipPath, "Unknown", $"não foi possível gravar o ZIP: {ex.Message}")]);
        }

        var items = report.Items.Select(i => new CliItem("package", i.ProviderId, i.PackageId, i.Name, i.Version, null, "incluído", i.Note)).ToList();
        var failures = report.Skipped.Select(i => new CliFailure($"{i.ProviderId}/{i.PackageId}", nameof(OperationErrorCode.NotSupported), i.Reason)).ToList();
        var code = report.ZipPath is null ? ExitCodes.Failure : failures.Count > 0 ? ExitCodes.Partial : ExitCodes.Success;
        var message = report.ZipPath is null ? "nenhum pacote pôde ser incluído; o ZIP não foi criado." : $"{items.Count} pacote(s) em {report.ZipPath}." + (report.Standalone ? "" : " Sem o Instalar.cmd: esta compilação não permite levá-lo.");
        return context.Emit(cli, command, code, StatusFor(code), message, items, failures);
    }

    public async Task<int> ExportAsync(CliArguments cli, CancellationToken ct)
    {
        var fullPath = Path.GetFullPath(cli.Positional(0)!);
        var snapshot = await services.Packages.SnapshotBundleAsync(null, ct);
        var filter = ProviderIdFor(cli.Value("source"));
        var includeVersions = cli.Has("include-versions");

        var entries = snapshot.Items
            .Where(entry => filter is null || entry.ProviderId == filter)
            .Select(entry => includeVersions ? entry : entry with { Version = null })
            .ToList();

        var format = fullPath.EndsWith(".ubundle", StringComparison.OrdinalIgnoreCase)
            ? BundleFormat.UniGetUI
            : BundleFormat.Winget;

        try
        {
            using var stream = File.Create(fullPath);
            PackageBundleCodec.Write(stream, new PackageBundle(entries), format);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var failure = new CliFailure(fullPath, "Unknown", $"não foi possível gravar o bundle: {ex.Message}");
            return context.Emit(cli, "export", ExitCodes.Failure, "failed", null, null, [failure]);
        }

        var code = ExitCodes.Success;
        return context.Emit(cli, "export", code, StatusFor(code),
            $"{entries.Count} pacote(s) exportado(s) para {fullPath}.", null, FailuresOf(snapshot));
    }

    public async Task<int> ImportAsync(CliArguments cli, CancellationToken ct)
    {
        var fullPath = Path.GetFullPath(cli.Positional(0)!);
        if (!File.Exists(fullPath))
        {
            return context.Emit(cli, "import", ExitCodes.Usage, "invalid_argument", null, null,
                [new CliFailure(fullPath, nameof(OperationErrorCode.InvalidArgument), "arquivo de bundle não encontrado.")]);
        }

        var parsed = PackageBundleCodec.Parse(await File.ReadAllBytesAsync(fullPath, ct));
        if (!parsed.IsSuccess || parsed.Value is null)
        {
            return context.Emit(cli, "import", ExitCodes.From(parsed), "invalid_argument", null, null,
                [FailureOf(fullPath, parsed)]);
        }

        var ignoreVersions = cli.Has("ignore-versions");
        var entries = parsed.Value.Entries
            .Select(entry => ignoreVersions ? entry with { Version = null } : entry)
            .ToList();

        IReadOnlyList<BundleItemResult> applied;
        using (var progress = context.ProgressFor(cli, Path.GetFileName(fullPath)))
            applied = await services.Packages.ApplyBundleAsync(new PackageBundle(entries), progress, ct);

        var ignoreUnavailable = cli.Has("ignore-unavailable");
        var items = new List<CliItem>();
        var failures = new List<CliFailure>();
        var code = ExitCodes.Success;
        var skipped = 0;

        foreach (var item in applied)
        {
            var result = item.Result;
            var unavailable = result.ErrorCode is OperationErrorCode.PackageNotFound or OperationErrorCode.ProviderUnavailable;
            if (!result.IsSuccess && ignoreUnavailable && unavailable)
            {
                skipped++;
                items.Add(OperationItem(item.Entry.PackageId, item.Entry.ProviderId, item.Entry.Name, result, "ignorado"));
                continue;
            }

            code = ExitCodes.Combine(code, ExitCodes.From(result));
            items.Add(OperationItem(item.Entry.PackageId, item.Entry.ProviderId, item.Entry.Name, result));
            if (!result.IsSuccess)
                failures.Add(FailureOf($"{item.Entry.ProviderId}/{item.Entry.PackageId}", result));
        }

        var message = $"{applied.Count} pacote(s) processado(s), {skipped} ignorado(s).";
        return context.Emit(cli, "import", code, StatusFor(code), message, items, failures);
    }
}
