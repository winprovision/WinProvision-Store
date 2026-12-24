using System.Runtime.InteropServices;
using WinProvision.Contracts.Packages;

namespace WinProvision.Providers.WinProvisionCatalog.Installer;

/// <summary>Arquivo interno declarado para instaladores compactados (ex.: ZIP portátil).</summary>
public sealed record CatalogNestedFileCandidate(
    string RelativeFilePath,
    string? PortableCommandAlias = null);

/// <summary>Dependência declarada para um instalador do catálogo v3.</summary>
public sealed record CatalogDependencyCandidate(
    string Id,
    string? MinVersion = null);

/// <summary>
/// Representação pura de um candidato de instalador extraído do manifesto de versão do catálogo v3
/// (desacoplada de <c>WinProvisionCatalog.Catalog</c> para preservar o isolamento modular).
/// </summary>
public sealed record CatalogInstallerCandidate
{
    public int Index { get; init; }
    public string Architecture { get; init; } = string.Empty;
    public string? Scope { get; init; }
    public string? Locale { get; init; }
    public string Type { get; init; } = string.Empty;
    public string? NestedType { get; init; }
    public IReadOnlyList<CatalogNestedFileCandidate> NestedFiles { get; init; } = [];
    public bool Installable { get; init; } = true;
    public string? UninstallableReason { get; init; }
    public string Elevation { get; init; } = "unknown";
    public string Url { get; init; } = string.Empty;
    public string Sha256 { get; init; } = string.Empty;
    public string? SilentArgs { get; init; }
    public string? CustomArgs { get; init; }
    public string? InstallSource { get; init; }
    public IReadOnlyList<int> SuccessCodes { get; init; } = [];
    public IReadOnlyList<int> RebootCodes { get; init; } = [];
    public IReadOnlyList<CatalogDependencyCandidate> Dependencies { get; init; } = [];
    public IReadOnlyList<string> WindowsFeatures { get; init; } = [];
    public string? MinimumOS { get; init; }
    public string? ProductCode { get; init; }
    public string? UpgradeCode { get; init; }
    public string? DisplayName { get; init; }
    public string? DisplayVersion { get; init; }
    public string? UpgradeBehavior { get; init; }
}

/// <summary>Parâmetros puros de entrada para escolha determinística de instalador do catálogo v3.</summary>
public sealed record InstallerSelectionRequest(
    string SystemArchitecture,
    PackageScope RequestedScope = PackageScope.Default,
    IReadOnlyList<string>? PreferredLocales = null,
    bool AllowElevation = true,
    bool AllowX64OnArm64 = true,
    bool MachineContext = false)
{
    /// <summary>Converte <see cref="Architecture"/> do runtime para o identificador usado no catálogo v3.</summary>
    public static string FromRuntimeArchitecture(Architecture architecture) =>
        architecture switch
        {
            Architecture.X64 => "x64",
            Architecture.X86 => "x86",
            Architecture.Arm64 => "arm64",
            Architecture.Arm => "arm",
            _ => architecture.ToString().ToLowerInvariant()
        };
}

/// <summary>Motivo tipado de falha na seleção de instalador do catálogo v3.</summary>
public enum InstallerSelectionFailure
{
    None = 0,
    NoInstallers = 1,
    NoCompatibleArchitecture = 2,
    NoMatchingScope = 3,
    NotInstallable = 4,
    ElevationRequired = 5,

    /// <summary>Só há instaladores por usuário (ou que recusam elevação) e o contexto é o SYSTEM.</summary>
    UnsuitableContext = 6
}

/// <summary>Resultado determinístico da seleção de instalador do catálogo v3.</summary>
public sealed record InstallerSelectionResult
{
    public bool IsSuccess => Selected is not null && Failure == InstallerSelectionFailure.None;
    public CatalogInstallerCandidate? Selected { get; init; }
    public int Index { get; init; } = -1;
    public InstallerSelectionFailure Failure { get; init; } = InstallerSelectionFailure.None;
    public string Reason { get; init; } = string.Empty;

    public static InstallerSelectionResult Success(CatalogInstallerCandidate selected, int index, string reason)
    {
        ArgumentNullException.ThrowIfNull(selected);
        return new InstallerSelectionResult
        {
            Selected = selected,
            Index = index,
            Failure = InstallerSelectionFailure.None,
            Reason = reason
        };
    }

    public static InstallerSelectionResult Fail(InstallerSelectionFailure failure, string reason)
    {
        if (failure == InstallerSelectionFailure.None)
            throw new ArgumentException("Falha deve ser diferente de None.", nameof(failure));

        return new InstallerSelectionResult
        {
            Selected = null,
            Index = -1,
            Failure = failure,
            Reason = reason
        };
    }
}
