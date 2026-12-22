using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.Provisioning;

/// <summary>
/// Office que um perfil declarativo pede. Exatamente uma fonte: <see cref="ConfigurationPath"/> (um <c>configuration.xml</c>
/// já verificado no disco) ou os parâmetros declarativos (<see cref="ProductId"/> e demais).
/// </summary>
public sealed record ProfileOfficeRequest(
    string? ConfigurationPath = null,
    string? ProductId = null,
    string? Channel = null,
    IReadOnlyList<string>? Languages = null,
    string Architecture = "x64",
    IReadOnlyList<string>? ExcludedApps = null);

/// <summary>Porta estreita pela qual o domínio de provisionamento instala o Office sem conhecer o módulo do ODT.</summary>
public interface IProfileOfficeApplier
{
    Task<OperationResult> InstallAsync(
        ProfileOfficeRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
