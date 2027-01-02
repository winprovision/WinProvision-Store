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

    private static readonly TargetEdition[] ConcreteEditions =
    [
        .. UnattendCatalogs.Editions
            .Where(e => e.Id is not UnattendCatalogs.InteractiveEdition and not UnattendCatalogs.FirmwareEdition)
            .Select(e => new TargetEdition(e.Id, ToWinPeEditionId(e.Id), e.Name)),
    ];

    private WindowsReleaseCatalogDocument _catalog;
    private readonly UiLayoutStore? _store;
    private bool _suppressNotify;
    private bool _versionPinned;

    public ProvisioningTargetViewModel(UiLayoutStore? store = null, WindowsReleaseCatalogDocument? initialCatalog = null)
    {
        _store = store;
        _catalog = initialCatalog ?? WindowsReleaseCatalog.LoadEmbedded();
        OsFamilies =
        [
            new(Windows11Family, "Windows 11"),
            new(Windows10Family, "Windows 10"),
        ];
        Editions = ConcreteEditions;

        var saved = _store?.GetProvisioningTarget();
        _osFamily = FindById(OsFamilies, saved?.OsFamily) ?? OsFamilies[0];

        Versions = new(GetVersionsFor(_osFamily.Id));

        _versionPinned = saved?.VersionPinned == true && !string.IsNullOrWhiteSpace(saved.Version);
        _version = (_versionPinned ? FindById(Versions, saved!.Version) : null)
            ?? GetDefaultVersion(_osFamily.Id, Versions);
        if (_versionPinned && !string.Equals(_version.Id, saved!.Version, StringComparison.OrdinalIgnoreCase))
            _versionPinned = false;
        _edition = FindEdition(saved?.Edition) ?? Editions.First(e => e.UnattendId == "pro");
    }

    public bool IsVersionPinned => _versionPinned;

    /// <summary>Aplica uma nova lista de versões (ex.: baixada do GitHub) sem travar a escolha do usuário.</summary>
    public void ApplyCatalog(WindowsReleaseCatalogDocument catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (!WindowsReleaseCatalog.Validate(catalog).IsSuccess)
            return;

        var previousId = SelectedRelease.Id;
        var wasSuppressing = _suppressNotify;
        _suppressNotify = true;
        try
        {
            _catalog = catalog;
            var nextVersions = GetVersionsFor(OsFamily.Id);
            Replace(Versions, nextVersions);

            if (_versionPinned && FindById(Versions, Version?.Id) is { } pinned)
            {
                Version = pinned;
            }
            else
            {
                _versionPinned = false;
                Version = GetDefaultVersion(OsFamily.Id, Versions);
            }
        }
        finally
        {
            _suppressNotify = wasSuppressing;
        }

        if (!string.Equals(previousId, SelectedRelease.Id, StringComparison.OrdinalIgnoreCase))
        {
            RaiseDerived();
            TargetChanged?.Invoke();
        }
    }

    public event Action? TargetChanged;

    public IReadOnlyList<TargetChoice> OsFamilies { get; }
    public ObservableCollection<TargetChoice> Versions { get; }
    public IReadOnlyList<TargetEdition> Editions { get; }

    [ObservableProperty] private TargetChoice _osFamily;
    [ObservableProperty] private TargetChoice _version;
    [ObservableProperty] private TargetEdition _edition;

    public bool IsWindows10 => OsFamily.Id == Windows10Family;
    public string ArchitectureId => X64Architecture;
    public bool HasTargetOsMismatchWithCurrentPc => IsWindows10 == OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    public WindowsReleaseInfo SelectedRelease => ResolveRelease(OsFamily.Id, Version.Id);
    public UnattendArchitecture SelectedUnattendArchitecture => UnattendArchitecture.Amd64;
    public string Summary => $"{OsFamily.Label} {Version.Label} · {Edition.Label} · {X64Architecture}";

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
            _versionPinned = false;
            Version = GetDefaultVersion(value.Id, Versions);
        }
        finally
        {
            _suppressNotify = wasSuppressing;
        }

        NotifyAndSave();
    }

    partial void OnVersionChanged(TargetChoice value)
    {
        if (value is null)
            return;
        if (!_suppressNotify)
            _versionPinned = true;
        NotifyAndSave();
    }

    partial void OnEditionChanged(TargetEdition value)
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
            var matchedRelease = WindowsReleaseCatalog.FindById(_catalog, config.Image.Download.ReleaseId)
                ?? config.Image.Download.ToReleaseInfo();
            if (FindById(OsFamilies, matchedRelease.OsFamily) is { } matchedFamily)
                OsFamily = matchedFamily;
            if (FindById(Versions, matchedRelease.Version) is { } matchedVersion)
            {
                Version = matchedVersion;
                _versionPinned = !matchedRelease.IsDefault;
            }

            var editionId = config.Image.Source == WinPeImageSource.LocalMedia
                ? config.Image.Local.EditionId
                : config.Image.Download.EditionId;
            if (FindEditionByWinPeId(editionId) is { } matchedEdition)
                Edition = matchedEdition;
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
        OnPropertyChanged(nameof(HasTargetOsMismatchWithCurrentPc));
        OnPropertyChanged(nameof(SelectedRelease));
        OnPropertyChanged(nameof(SelectedUnattendArchitecture));
        OnPropertyChanged(nameof(Summary));
    }

    private void Save() => _store?.SaveProvisioningTarget(new ProvisioningTargetData
    {
        OsFamily = OsFamily.Id,
        Version = _versionPinned ? Version.Id : null,
        VersionPinned = _versionPinned,
        Edition = Edition.UnattendId,
        Architecture = X64Architecture,
    });

    private IReadOnlyList<TargetChoice> GetVersionsFor(string osFamily) =>
        [.. WindowsReleaseCatalog.GetByFamily(_catalog, osFamily).Select(r => new TargetChoice(r.Version, r.Version))];

    private TargetChoice GetDefaultVersion(string osFamily, IReadOnlyList<TargetChoice> versions)
    {
        var defaultRelease = WindowsReleaseCatalog.GetDefault(_catalog, osFamily);
        return (defaultRelease is not null ? FindById(versions, defaultRelease.Version) : null) ?? versions[0];
    }

    private WindowsReleaseInfo ResolveRelease(string osFamily, string version) =>
        WindowsReleaseCatalog.GetByFamily(_catalog, osFamily)
            .FirstOrDefault(r => string.Equals(r.Version, version, StringComparison.OrdinalIgnoreCase))
        ?? WindowsReleaseCatalog.GetDefault(_catalog, osFamily)
        ?? _catalog.Releases[0];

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
