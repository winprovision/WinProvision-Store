using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe;
using WinProvision.Gui.Shell;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Item tipado de uma lista do seletor único acima das cinco abas.</summary>
public sealed record TargetChoice(string Id, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Mapeamento entre uma edição concreta do seletor único e os IDs usados pelo Unattend e pelo WinPE.</summary>
public sealed record TargetEdition(string UnattendId, string WinPeId, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// Seletor único acima das cinco abas de Provisionamento (Windows, versão, edição e arquitetura).
/// Guarda a última escolha em <see cref="UiLayoutStore"/> sem alterar perfis nem a CLI.
/// </summary>
public sealed partial class ProvisioningTargetViewModel : ObservableObject
{
    public const string Windows11Family = "win11";
    public const string Windows10Family = "win10";
    public const string X64Architecture = "x64";
    public const string X86Architecture = "x86";

    private static readonly TargetChoice[] Win11Versions =
    [
        new("24H2", "24H2"),
        new("25H2", "25H2"),
        new("26H2", "26H2"),
    ];

    private static readonly TargetChoice[] Win10Versions =
    [
        new("22H2", "22H2"),
    ];

    private static readonly TargetChoice[] Win11Architectures =
    [
        new(X64Architecture, "64-bit (x64)"),
    ];

    private static readonly TargetChoice[] Win10Architectures =
    [
        new(X64Architecture, "64-bit (x64)"),
        new(X86Architecture, "32-bit (x86)"),
    ];

    private static readonly IReadOnlyList<TargetEdition> ConcreteEditions =
    [
        .. UnattendCatalogs.Editions
            .Where(e => e.Id is not UnattendCatalogs.InteractiveEdition and not UnattendCatalogs.FirmwareEdition)
            .Select(e => new TargetEdition(e.Id, ToWinPeEditionId(e.Id), e.Name)),
    ];

    private readonly UiLayoutStore? _store;
    private bool _suppressNotify;

    public ProvisioningTargetViewModel(UiLayoutStore? store = null)
    {
        _store = store;
        OsFamilies =
        [
            new(Windows11Family, "Windows 11"),
            new(Windows10Family, "Windows 10"),
        ];
        Editions = ConcreteEditions;

        var saved = _store?.GetProvisioningTarget();
        _osFamily = FindById(OsFamilies, saved?.OsFamily) ?? OsFamilies[0];

        Versions = new(GetVersionsFor(_osFamily.Id));
        Architectures = new(GetArchitecturesFor(_osFamily.Id));

        _version = FindById(Versions, saved?.Version) ?? GetDefaultVersion(_osFamily.Id, Versions);
        _edition = FindEdition(saved?.Edition) ?? Editions.First(e => e.UnattendId == "pro");
        _architecture = FindById(Architectures, saved?.Architecture) ?? Architectures[0];
    }

    public event Action? TargetChanged;

    public IReadOnlyList<TargetChoice> OsFamilies { get; }
    public ObservableCollection<TargetChoice> Versions { get; }
    public IReadOnlyList<TargetEdition> Editions { get; }
    public ObservableCollection<TargetChoice> Architectures { get; }

    [ObservableProperty] private TargetChoice _osFamily;
    [ObservableProperty] private TargetChoice _version;
    [ObservableProperty] private TargetEdition _edition;
    [ObservableProperty] private TargetChoice _architecture;

    public bool IsWindows10 => OsFamily.Id == Windows10Family;
    public bool IsX86 => Architecture.Id == X86Architecture;
    public bool IsUnsupportedMediaArchitecture => IsX86;
    public bool HasTargetOsMismatchWithCurrentPc => IsWindows10 == OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    public WindowsRelease SelectedRelease => ToWindowsRelease(OsFamily.Id, Version.Id);
    public UnattendArchitecture SelectedUnattendArchitecture => ToUnattendArchitecture(Architecture.Id);
    public string Summary => $"{OsFamily.Label} {Version.Label} · {Edition.Label} · {Architecture.Id}";

    partial void OnOsFamilyChanged(TargetChoice value)
    {
        if (value is null)
            return;

        var wasSuppressing = _suppressNotify;
        _suppressNotify = true;
        try
        {
            var nextVersions = GetVersionsFor(value.Id);
            Replace(Versions, nextVersions);
            if (FindById(Versions, Version?.Id) is not { } keptVersion)
                Version = GetDefaultVersion(value.Id, Versions);
            else
                Version = keptVersion;

            var nextArchitectures = GetArchitecturesFor(value.Id);
            Replace(Architectures, nextArchitectures);
            if (FindById(Architectures, Architecture?.Id) is not { } keptArch)
                Architecture = Architectures[0];
            else
                Architecture = keptArch;
        }
        finally
        {
            _suppressNotify = wasSuppressing;
        }

        NotifyAndSave();
    }

    partial void OnVersionChanged(TargetChoice value)
    {
        if (value is not null)
            NotifyAndSave();
    }

    partial void OnEditionChanged(TargetEdition value)
    {
        if (value is not null)
            NotifyAndSave();
    }

    partial void OnArchitectureChanged(TargetChoice value)
    {
        if (value is not null)
            NotifyAndSave();
    }

    /// <summary>Atualiza o seletor a partir de um <c>winpe-config.json</c> carregado, mantendo o que não existir aqui.</summary>
    public void ApplyFromWinPeConfig(WinPeAutonomousConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        _suppressNotify = true;
        try
        {
            var (family, version) = FromWindowsRelease(config.Image.Download.Release);
            if (FindById(OsFamilies, family) is { } matchedFamily)
                OsFamily = matchedFamily;
            if (FindById(Versions, version) is { } matchedVersion)
                Version = matchedVersion;

            var editionId = config.Image.Source == WinPeImageSource.LocalMedia
                ? config.Image.Local.EditionId
                : config.Image.Download.EditionId;
            if (FindEditionByWinPeId(editionId) is { } matchedEdition)
                Edition = matchedEdition;

            if (FindById(Architectures, config.Image.Download.Architecture) is { } matchedArch)
                Architecture = matchedArch;
        }
        finally
        {
            _suppressNotify = false;
        }

        RaiseDerived();
        Save();
    }

    private void NotifyAndSave()
    {
        if (_suppressNotify)
            return;

        RaiseDerived();
        Save();
        TargetChanged?.Invoke();
    }

    private void RaiseDerived()
    {
        OnPropertyChanged(nameof(IsWindows10));
        OnPropertyChanged(nameof(IsX86));
        OnPropertyChanged(nameof(IsUnsupportedMediaArchitecture));
        OnPropertyChanged(nameof(HasTargetOsMismatchWithCurrentPc));
        OnPropertyChanged(nameof(SelectedRelease));
        OnPropertyChanged(nameof(SelectedUnattendArchitecture));
        OnPropertyChanged(nameof(Summary));
    }

    private void Save() => _store?.SaveProvisioningTarget(new ProvisioningTargetData
    {
        OsFamily = OsFamily.Id,
        Version = Version.Id,
        Edition = Edition.UnattendId,
        Architecture = Architecture.Id,
    });

    private static IReadOnlyList<TargetChoice> GetVersionsFor(string osFamily) =>
        osFamily == Windows10Family ? Win10Versions : Win11Versions;

    private static IReadOnlyList<TargetChoice> GetArchitecturesFor(string osFamily) =>
        osFamily == Windows10Family ? Win10Architectures : Win11Architectures;

    private static TargetChoice GetDefaultVersion(string osFamily, IReadOnlyList<TargetChoice> versions) =>
        osFamily == Windows10Family ? versions[0] : versions.FirstOrDefault(v => v.Id == "25H2") ?? versions[0];

    private static void Replace(ObservableCollection<TargetChoice> target, IReadOnlyList<TargetChoice> items)
    {
        target.Clear();
        foreach (var item in items)
            target.Add(item);
    }

    public static string ToWinPeEditionId(string unattendEditionId) => unattendEditionId switch
    {
        "home" => "Core",
        "home_n" => "CoreN",
        "home_single" => "CoreSingleLanguage",
        "pro" => "Professional",
        "pro_n" => "ProfessionalN",
        "pro_education" => "ProfessionalEducation",
        "pro_education_n" => "ProfessionalEducationN",
        "pro_workstations" => "ProfessionalWorkstation",
        "pro_workstations_n" => "ProfessionalWorkstationN",
        "education" => "Education",
        "education_n" => "EducationN",
        "enterprise" => "Enterprise",
        "enterprise_n" => "EnterpriseN",
        _ => "Professional",
    };

    public static WindowsRelease ToWindowsRelease(string osFamily, string version) => (osFamily, version) switch
    {
        (Windows10Family, _) => WindowsRelease.Windows10Version22H2,
        (Windows11Family, "24H2") => WindowsRelease.Windows11Version24H2,
        (Windows11Family, "26H2") => WindowsRelease.Windows11Version26H2,
        _ => WindowsRelease.Windows11Version25H2,
    };

    public static (string OsFamily, string Version) FromWindowsRelease(WindowsRelease release) => release switch
    {
        WindowsRelease.Windows10Version22H2 => (Windows10Family, "22H2"),
        WindowsRelease.Windows11Version24H2 => (Windows11Family, "24H2"),
        WindowsRelease.Windows11Version26H2 => (Windows11Family, "26H2"),
        _ => (Windows11Family, "25H2"),
    };

    public static UnattendArchitecture ToUnattendArchitecture(string architectureId) => architectureId.ToLowerInvariant() switch
    {
        X86Architecture => UnattendArchitecture.X86,
        "arm64" => UnattendArchitecture.Arm64,
        _ => UnattendArchitecture.Amd64,
    };

    private static TargetChoice? FindById(IReadOnlyList<TargetChoice> items, string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : items.FirstOrDefault(i => string.Equals(i.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));

    private TargetEdition? FindEdition(string? unattendId) =>
        string.IsNullOrWhiteSpace(unattendId)
            ? null
            : Editions.FirstOrDefault(e => string.Equals(e.UnattendId, unattendId.Trim(), StringComparison.OrdinalIgnoreCase));

    private TargetEdition? FindEditionByWinPeId(string? winPeEditionId)
    {
        if (string.IsNullOrWhiteSpace(winPeEditionId))
            return null;

        var normalized = WindowsImageCatalog.NormalizeEditionId(winPeEditionId);
        return Editions.FirstOrDefault(e => string.Equals(e.WinPeId, normalized, StringComparison.OrdinalIgnoreCase));
    }
}
