using WinProvision.Contracts.Operations;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>Entrega as imagens citadas pelo perfil como arquivos locais.</summary>
public interface IProfileAssets
{
    Task<OperationResult<string>> GetFileAsync(ProfileFileRef item, CancellationToken cancellationToken = default);
}

public sealed record LoadedProfile(ProvisioningProfile Profile, IProfileAssets Assets);

public interface IProfileSource
{
    Task<OperationResult<LoadedProfile>> LoadAsync(CancellationToken cancellationToken = default);
}
