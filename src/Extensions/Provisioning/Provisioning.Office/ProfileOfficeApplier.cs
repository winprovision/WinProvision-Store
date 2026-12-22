using System.Xml.Linq;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Provisioning;

namespace WinProvision.Providers.Provisioning.Office;

/// <summary>
/// Instala o Office pedido por um perfil declarativo. Um perfil pode vir de um Gist ou de um pendrive; por isso o
/// <c>configuration.xml</c> citado nunca carrega chave de produto nem origem arbitrária de arquivos.
/// </summary>
public sealed class ProfileOfficeApplier(OfficeInstaller installer) : IProfileOfficeApplier
{
    private readonly OfficeInstaller _installer = installer ?? throw new ArgumentNullException(nameof(installer));

    public async Task<OperationResult> InstallAsync(
        ProfileOfficeRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ConfigurationPath is { } path)
        {
            var problem = ValidateConfigurationFile(path);
            return problem is not null
                ? OperationResult.Fail(OperationErrorCode.InvalidArgument, problem)
                : await _installer.InstallFromConfigAsync(null, path, progress, cancellationToken).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(request.ProductId))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "O perfil não informa o produto do Office.");

        var plan = new OfficeDeploymentPlan(
            request.ProductId,
            request.Languages is { Count: > 0 } languages ? languages : ["MatchOS"],
            request.ExcludedApps ?? [],
            request.Channel ?? OfficeCatalog.DefaultChannel(request.ProductId),
            request.Architecture.Equals("x86", StringComparison.OrdinalIgnoreCase) ? "32" : "64");
        var built = OfficeConfigurationBuilder.Build(plan);
        return built.Value is null
            ? OperationResult.Fail(built.ErrorCode, built.Message!)
            : await _installer.InstallAsync(null, plan, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Recusa o que um perfil não pode trazer: DTD, chave de produto (<c>PIDKEY</c>) e pastas de origem
    /// (<c>SourcePath</c>, <c>UpdatePath</c>). Devolve o motivo, ou <c>null</c> se o arquivo é aceitável.
    /// </summary>
    public static string? ValidateConfigurationFile(string path)
    {
        var loaded = OfficeConfigurationBuilder.Load(path);
        if (loaded.Value is null)
            return loaded.Message;

        var document = XDocument.Parse(loaded.Value);
        var root = document.Root!;
        if (root.Element("Add") is null)
            return "O configuration.xml do perfil não tem <Add>.";

        foreach (var attribute in root.DescendantsAndSelf().SelectMany(e => e.Attributes()))
        {
            var name = attribute.Name.LocalName;
            if (name.Equals("PIDKEY", StringComparison.OrdinalIgnoreCase))
                return "O configuration.xml de um perfil não pode conter chave de produto (PIDKEY).";
            if (name is "SourcePath" or "UpdatePath")
                return $"O configuration.xml de um perfil não pode definir {name}.";
        }

        return null;
    }
}
