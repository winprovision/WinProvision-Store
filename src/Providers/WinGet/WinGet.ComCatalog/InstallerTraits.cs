// Regra de pré-elevação adaptada do WinGetPkgOperationHelper do UniGetUI (MIT) — Copyright (c) Martí Climent.
using WinProvision.Contracts.Packages;

namespace WinProvision.Providers.WinGet.ComCatalog;

public enum ManifestElevation
{
    Unspecified,
    Required,
    Prohibited,
    ElevatesSelf
}

/// <param name="Elevation">"ElevationRequirement" do instalador escolhido.</param>
/// <param name="MachineScope">O instalador escolhido é para todos os usuários.</param>
public sealed record InstallerTraits(ManifestElevation Elevation, bool MachineScope)
{
    /// <summary>Iniciar já elevado, para o instalador não abrir o próprio UAC fora do cache.</summary>
    public bool NeedsElevation(PackageScope requested) =>
        Elevation == ManifestElevation.Required
        || (Elevation != ManifestElevation.Prohibited && requested != PackageScope.User
            && (Elevation == ManifestElevation.ElevatesSelf || MachineScope));
}
