using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Providers;
using WinProvision.Engine.Base.Bundles;
using WinProvision.Cli.Runtime;
using static WinProvision.Cli.Commands.CliContext;
using WinProvision.Orchestration;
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
        return context.EmitOperation(cli, $"source {cli.Subcommand}", targetId, result);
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

        var applied = await services.Packages.ApplyBundleAsync(new PackageBundle(entries), context.ProgressFor(cli), ct);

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
